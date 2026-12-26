//! Personal ticket notes and local follow-up drafts. The host supplies the same validated
//! workplace.json v1 object as WorkplaceStore.Load, scoped to the current session.
//! This module never opens an installation, a cache file or a connection to GLPI.

use crate::bridge::{OperationError, event};
use chrono::{DateTime, Datelike, FixedOffset, Timelike};
use serde_json::{Value, json};

pub const PERSONAL: &str = "workplace.personal.save";
pub const DRAFT: &str = "workplace.draft.save";

type Result<T> = std::result::Result<T, OperationError>;
const INVALID: OperationError = OperationError::Failed("L’espace personnel est invalide.");
const MISSING: OperationError =
    OperationError::Failed("Ce dossier n’est plus conservé. Ouvrez-le à nouveau depuis le relevé.");
const CHECKLIST: OperationError = OperationError::Failed("La liste de vérification est invalide.");

/// Trusted host values. Revision is the current observation, not a version of the notes.
pub struct Session<'a> {
    pub profile: &'a str,
    pub revision: i64,
    pub now: DateTime<FixedOffset>,
}

#[derive(Debug, PartialEq)]
pub enum CacheChange<'a> {
    None,
    Save(&'a str),
    Remove(&'a str),
}

/// The host owns the session lock, ticket URL/key validation and the storage format.
/// Revalidate the whole document, including the 12 MiB limit, before replacing it.
/// Save the offline copy before the document, remove it only after successful replacement.
/// Refuse failed writes and stale snapshots. Never replace a broken file with defaults.
pub trait WorkplaceStore {
    fn current(&self) -> Result<&Value>;
    fn commit(&mut self, next: Value, cache: CacheChange<'_>) -> Result<()>;
}

#[derive(Debug)]
pub struct Saved {
    pub result: Value,
    /// WebView event to publish after commit, before returning result to the page.
    pub changed: String,
}

fn text(value: &Value, limit: usize) -> Result<&str> {
    match value {
        Value::Null => Ok(""),
        Value::String(s) if s.encode_utf16().count() <= limit => Ok(s),
        _ => Err(OperationError::Failed("Champ texte invalide ou trop long.")),
    }
}

fn clean(value: &Value, limit: usize, multiline: bool) -> Result<Value> {
    let source = text(value, limit)?;
    if source
        .chars()
        .any(|c| c.is_control() && !(multiline && matches!(c, '\r' | '\n' | '\t')))
    {
        return Err(OperationError::Failed(
            "Caractère non autorisé dans le texte personnel.",
        ));
    }
    Ok(Value::String(source.trim().replace("\r\n", "\n")))
}

fn flag(value: &Value) -> Result<bool> {
    value
        .as_bool()
        .ok_or(OperationError::Failed("Choix invalide."))
}

// The WebView sends Date.toISOString() or an empty string. Stored DateTimeOffsets may
// preserve a different offset for the same instant, which must not reset a reminder.
fn offset(value: &Value) -> Result<Option<DateTime<FixedOffset>>> {
    let raw = text(value, 80)?;
    if raw.is_empty() {
        return Ok(None);
    }
    let date = DateTime::parse_from_rfc3339(raw)
        .ok()
        .filter(|t| {
            (1..=9999).contains(&t.year())
                && (1..=9999).contains(&t.naive_utc().year())
                && t.offset().local_minus_utc().abs() <= 14 * 3600
                && t.nanosecond() < 1_000_000_000
        })
        .ok_or(OperationError::Failed("Date invalide."))?;
    Ok(date.with_nanosecond(date.nanosecond() / 100 * 100))
}

fn timestamp(date: Option<DateTime<FixedOffset>>) -> Value {
    let Some(t) = date else {
        return Value::Null;
    };
    let mut stamp = t.format("%Y-%m-%dT%H:%M:%S").to_string();
    let fraction = format!("{:07}", t.nanosecond() / 100);
    if t.nanosecond() >= 100 {
        stamp.push('.');
        stamp.push_str(fraction.trim_end_matches('0'));
    }
    stamp.push_str(&t.offset().to_string());
    Value::String(stamp)
}

fn checklist(value: &Value) -> Result<Value> {
    let items = value
        .as_array()
        .filter(|items| items.len() <= 40)
        .ok_or(CHECKLIST)?;
    let mut result = Vec::with_capacity(items.len());
    for item in items {
        // WorkArgument deserializes nested fields case-insensitively.
        let mut row = json!({"Text": "", "Done": false});
        for (name, value) in item.as_object().ok_or(CHECKLIST)? {
            if name.eq_ignore_ascii_case("text") {
                row["Text"] = clean(value, 500, false)?;
            } else if name.eq_ignore_ascii_case("done") {
                row["Done"] = flag(value)?.into();
            }
        }
        result.push(row);
    }
    Ok(Value::Array(result))
}

fn patch(ticket: &mut Value, args: &Value, next_order: i64, session: &Session<'_>) -> Result<()> {
    for (name, field, limit) in [
        ("notes", "Notes", 8000),
        ("snoozeReason", "SnoozeReason", 1200),
    ] {
        if !args[name].is_null() {
            ticket[field] = clean(&args[name], limit, true)?;
        }
    }
    for (name, field) in [("pinned", "Pinned"), ("offline", "Offline")] {
        if let Some(value) = args.get(name) {
            ticket[field] = flag(value)?.into();
        }
    }
    if let Some(items) = args.get("checklist") {
        ticket["Checklist"] = checklist(items)?;
    }
    if let Some(raw) = args.get("reminderAt") {
        let when = offset(raw)?;
        if when != offset(&ticket["ReminderAt"])? {
            ticket["ReminderAcknowledgedAt"] = Value::Null;
            ticket["ReminderContact"] = "".into();
            ticket["ReminderZone"] = "".into();
        }
        if when.is_some() && args.get("reminderContact").is_some() {
            ticket["ReminderContact"] = clean(&args["reminderContact"], 150, false)?;
            ticket["ReminderZone"] = clean(&args["reminderZone"], 100, false)?;
        }
        ticket["ReminderAt"] = timestamp(when);
    }
    if let Some(raw) = args.get("snoozedUntil") {
        ticket["SnoozedUntil"] = timestamp(offset(raw)?);
    }
    if args
        .get("acknowledge")
        .map(flag)
        .transpose()?
        .unwrap_or(false)
    {
        ticket["ReminderAcknowledgedAt"] = timestamp(Some(session.now));
    }
    if let Some(queued) = args.get("queued") {
        if !flag(queued)? {
            ticket["QueueOrder"] = Value::Null;
        } else if ticket["QueueOrder"].is_null() {
            ticket["QueueOrder"] = next_order.into();
        }
    }
    Ok(())
}

// The on-disk object contains private read evidence. WorkPersonalView exposes only
// these fields and never reflects arbitrary properties from a browser patch.
fn fields(item: &Value, names: &str) -> Value {
    let mut result = json!({});
    for name in names.split_ascii_whitespace() {
        let mut key = name.to_owned();
        key[..1].make_ascii_lowercase();
        result[key] = item[name].clone();
    }
    result
}

fn personal_view(ticket: &Value) -> Result<Value> {
    let mut view = fields(ticket, "Key Id Url Title Pinned Offline QueueOrder Notes ReminderAt ReminderContact ReminderZone
        ReminderAcknowledgedAt SnoozedUntil SnoozeReason LastOpenedAt LastReadAt FollowupDraft LastActionReceipt PreferredSection");
    view["readingPosition"] = fields(
        &ticket["ReadingPosition"],
        "SectionKey Search WholeTicketSearch IntelligenceSearch ViewMode Type Author From To ScrollOffset RowIndex PageIndex",
    );
    view["checklist"] = Value::Array(
        ticket["Checklist"]
            .as_array()
            .ok_or(INVALID)?
            .iter()
            .map(|item| fields(item, "Text Done"))
            .collect(),
    );
    Ok(view)
}

/// Neither save operation takes a GLPI observation revision from the caller.
/// An editor can still save a local note after the GLPI list has refreshed.
pub fn save(
    store: &mut impl WorkplaceStore,
    session: &Session<'_>,
    operation: &str,
    args: &Value,
) -> Result<Saved> {
    if !matches!(session.profile, "tech" | "admin") {
        return Err(OperationError::Failed(
            "Cette opération nécessite le profil Technicien ou Administrateur.",
        ));
    }
    if !matches!(operation, PERSONAL | DRAFT) || !args.is_object() {
        return Err(OperationError::Failed(
            "Opération inconnue ou paramètres invalides.",
        ));
    }
    let key = text(&args["ticketKey"], 64)?;
    let mut next = store.current()?.clone();
    if next["Version"] != 1
        || next["OpenTicketKeys"]
            .as_array()
            .is_none_or(|keys| keys.len() > 12)
    {
        return Err(INVALID);
    }
    let tickets = next["Tickets"]
        .as_array_mut()
        .filter(|list| list.len() <= 500)
        .ok_or(INVALID)?;
    let mut keys = std::collections::HashSet::new();
    let mut next_order = 0;
    for ticket in tickets.iter() {
        let id = ticket["Key"].as_str().ok_or(INVALID)?;
        if id.len() != 64 || !id.bytes().all(|b| b.is_ascii_hexdigit()) || !keys.insert(id) {
            return Err(INVALID);
        }
        if !ticket["QueueOrder"].is_null() {
            let order = ticket["QueueOrder"]
                .as_i64()
                .filter(|n| (0..=500).contains(n))
                .ok_or(INVALID)?;
            next_order = next_order.max((order + 1).min(499));
        }
    }
    let ticket = tickets
        .iter_mut()
        .find(|t| t["Key"] == key)
        .ok_or(MISSING)?;
    let mut cache = CacheChange::None;
    let result = if operation == DRAFT {
        ticket["FollowupDraft"] = clean(&args["text"], 20000, true)?;
        json!({"saved":true})
    } else {
        let previous = flag(&ticket["Offline"])?;
        patch(ticket, args, next_order, session)?;
        if previous != flag(&ticket["Offline"])? {
            cache = if previous {
                CacheChange::Remove(key)
            } else {
                CacheChange::Save(key)
            };
        }
        personal_view(ticket)?
    };
    let changed = event("workplace.changed", json!({"revision":session.revision}))?;
    store.commit(next, cache)?;
    Ok(Saved { result, changed })
}

#[cfg(test)]
mod tests {
    use super::*;

    const KEY: &str = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    const REFUSED: OperationError = OperationError::Failed("Écriture refusée.");

    struct Memory {
        doc: Value,
        refuse: bool,
        cache: Vec<bool>,
    }

    impl WorkplaceStore for Memory {
        fn current(&self) -> Result<&Value> {
            Ok(&self.doc)
        }

        fn commit(&mut self, next: Value, cache: CacheChange<'_>) -> Result<()> {
            if self.refuse {
                return Err(REFUSED);
            }
            match cache {
                CacheChange::Save(KEY) => self.cache.push(true),
                CacheChange::Remove(KEY) => self.cache.push(false),
                CacheChange::None => (),
                _ => panic!("Cache d’un autre dossier"),
            }
            self.doc = next;
            Ok(())
        }
    }

    fn session(profile: &str) -> Session<'_> {
        Session {
            profile,
            revision: 42,
            now: DateTime::parse_from_rfc3339("2026-03-20T14:00:00+01:00").unwrap(),
        }
    }

    fn fixture() -> Memory {
        Memory {
            doc: json!({"Version":1,"OpenTicketKeys":[KEY],"OtherSetting":"kept","Tickets":[
                {"Key":KEY,"Id":"8","Url":"https://assistance.example/front/ticket.form.php?id=8",
                 "Title":"Exemple","Pinned":false,"Offline":false,"Notes":"Note","FollowupDraft":"Texte",
                 "ReadingPosition":{"PageIndex":2,"Other":"privé"},"Checklist":[],"QueueOrder":null,
                 "RowFingerprints":{},"LastReadSource":{"Context":"privé"},"ReminderAt":"2026-03-20T14:00:00+01:00",
                 "ReminderAcknowledgedAt":"2026-03-20T13:00:00+01:00","ReminderContact":"Accueil","ReminderZone":"Europe/Paris"},
                {"Key":"b".repeat(64),"QueueOrder":13,"Notes":"autre dossier"}
            ]}),
            refuse: false,
            cache: Vec::new(),
        }
    }

    fn call(store: &mut Memory, operation: &str, mut args: Value) -> Result<Saved> {
        args["ticketKey"] = KEY.into();
        save(store, &session("tech"), operation, &args)
    }

    #[test]
    fn local_patch_preserves_evidence_and_returns_only_public_fields() {
        let mut store = fixture();
        let original = store.doc.clone();
        let saved = call(
            &mut store,
            PERSONAL,
            json!({
                "revision":1,"notes":"  Une note\r\nprivée\t!  ","pinned":true,"queued":true,
                "checklist":[{"text":"  Vérifier  ","done":true},{"Text":"Relancer"}],
                "snoozedUntil":"2026-03-21T16:00:00.000Z","snoozeReason":" Attente\r\nretour ",
                "id":"autre","lastReadSource":null,"followupDraft":"non"
            }),
        )
        .unwrap();
        let view = saved.result;
        assert_eq!(view["notes"], "Une note\nprivée\t!");
        assert_eq!(view["id"], "8");
        assert_eq!(view["followupDraft"], "Texte");
        assert_eq!(view["queueOrder"], 14);
        assert_eq!(view["pinned"], true);
        assert_eq!(view["snoozedUntil"], "2026-03-21T16:00:00+00:00");
        assert_eq!(view["snoozeReason"], "Attente\nretour");
        assert_eq!(
            view["checklist"],
            json!([{"text":"Vérifier","done":true},{"text":"Relancer","done":false}])
        );
        assert_eq!(view["readingPosition"]["pageIndex"], 2);
        assert!(view.get("lastReadSource").is_none());
        assert!(view["readingPosition"].get("other").is_none());
        assert!(view.get("rowFingerprints").is_none());
        assert_eq!(
            store.doc["Tickets"][0]["LastReadSource"],
            original["Tickets"][0]["LastReadSource"]
        );
        assert_eq!(
            store.doc["Tickets"][0]["Checklist"][0],
            json!({"Done":true,"Text":"Vérifier"})
        );
        assert_eq!(store.doc["Tickets"][1], original["Tickets"][1]);
        assert_eq!(store.doc["OtherSetting"], "kept");
        assert_eq!(
            serde_json::from_str::<Value>(&saved.changed).unwrap(),
            json!({"type":"event","name":"workplace.changed","data":{"revision":42}})
        );
    }

    #[test]
    fn drafts_never_replace_personal_notes() {
        let mut store = fixture();
        let saved = save(
            &mut store,
            &session("admin"),
            DRAFT,
            &json!({"ticketKey":KEY,"text":" Test\r\nsuite ","notes":"autre"}),
        )
        .unwrap();
        assert_eq!(saved.result, json!({"saved":true}));
        assert_eq!(store.doc["Tickets"][0]["FollowupDraft"], "Test\nsuite");
        let view = call(&mut store, PERSONAL, json!({"notes":null}))
            .unwrap()
            .result;
        assert_eq!(view["notes"], "Note");
        assert_eq!(view["followupDraft"], "Test\nsuite");
        call(&mut store, DRAFT, json!({"text":null})).unwrap();
        assert_eq!(store.doc["Tickets"][0]["FollowupDraft"], "");
    }

    #[test]
    fn forged_role_unknown_key_and_wrong_operation_cannot_write() {
        let mut store = fixture();
        let original = store.doc.clone();
        for op in [DRAFT, PERSONAL] {
            for profile in ["user", "Tech", ""] {
                assert!(
                    save(
                        &mut store,
                        &session(profile),
                        op,
                        &json!({"ticketKey":KEY,"profile":"admin"})
                    )
                    .is_err()
                );
            }
            assert_eq!(
                save(
                    &mut store,
                    &session("tech"),
                    op,
                    &json!({"ticketKey":"c".repeat(64)})
                )
                .unwrap_err(),
                MISSING
            );
        }
        assert!(call(&mut store, "workplace.personal.remove", json!({})).is_err());
        assert_eq!(store.doc, original);
    }

    #[test]
    fn failed_save_or_corrupt_document_never_acknowledges_a_write() {
        let mut store = fixture();
        store.refuse = true;
        let original = store.doc.clone();
        for op in [DRAFT, PERSONAL] {
            assert_eq!(
                call(
                    &mut store,
                    op,
                    json!({"notes":"test","text":"suite","offline":true})
                )
                .unwrap_err(),
                REFUSED
            );
        }
        assert_eq!(store.doc, original);
        assert!(store.cache.is_empty());
        store.refuse = false;
        store.doc["Tickets"][1]["Key"] = KEY.into();
        assert_eq!(
            call(&mut store, PERSONAL, json!({"notes":"test"})).unwrap_err(),
            INVALID
        );
        store.doc["Version"] = 2.into();
        assert_eq!(
            call(&mut store, DRAFT, json!({"text":"test"})).unwrap_err(),
            INVALID
        );
    }

    #[test]
    fn invalid_patches_are_atomic_and_lengths_count_utf16_before_trimming() {
        let mut store = fixture();
        for (field, op, n) in [("notes", PERSONAL, 4000), ("text", DRAFT, 10000)] {
            let at_limit = "😀".repeat(n);
            call(&mut store, op, json!({(field):at_limit})).unwrap();
            assert!(call(&mut store, op, json!({(field):format!("{at_limit} ")})).is_err());
        }
        let original = store.doc.clone();
        for mut bad in [
            json!({"checklist":vec![json!({"text":"À faire"});41]}),
            json!({"checklist":[{"text":"Deux\nlignes"}]}),
            json!({"checklist":[{"text":"x".repeat(501)}]}),
            json!({"checklist":[{"done":"non"}]}),
            json!({"checklist":[null]}),
            json!({"snoozeReason":"\u{7f}"}),
            json!({"reminderAt":"2026-02-31T12:00:00Z"}),
            json!({"snoozedUntil":"2026-01-02T03:04:05+15:00"}),
            json!({"queued":null}),
            json!({"offline":1}),
        ] {
            bad["notes"] = "Invalide".into();
            assert!(call(&mut store, PERSONAL, bad).is_err());
            assert_eq!(store.doc, original);
        }
    }

    #[test]
    fn changing_the_reminder_instant_resets_contact_and_acknowledgement() {
        let mut store = fixture();
        let unchanged = call(
            &mut store,
            PERSONAL,
            json!({"reminderAt":"2026-03-20T13:00:00.000Z"}),
        )
        .unwrap()
        .result;
        assert_eq!(unchanged["reminderContact"], "Accueil");
        assert!(unchanged["reminderAcknowledgedAt"].is_string());
        let next = call(
            &mut store,
            PERSONAL,
            json!({"reminderAt":"2026-03-20T14:00:00.100Z"}),
        )
        .unwrap()
        .result;
        assert_eq!(next["reminderAt"], "2026-03-20T14:00:00.1+00:00");
        assert_eq!(next["reminderContact"], "");
        assert!(next["reminderAcknowledgedAt"].is_null());
        let ack=call(&mut store,PERSONAL,json!({"acknowledge":true,"reminderAt":"2026-03-20T15:00:00Z","reminderContact":" Bureau ","reminderZone":"UTC"})).unwrap().result;
        assert_eq!(ack["reminderContact"], "Bureau");
        assert_eq!(ack["reminderZone"], "UTC");
        assert_eq!(ack["reminderAcknowledgedAt"], "2026-03-20T14:00:00+01:00");
        let removed = call(&mut store, PERSONAL, json!({"reminderAt":""}))
            .unwrap()
            .result;
        assert!(removed["reminderAt"].is_null());
        assert_eq!(removed["reminderZone"], "");
    }

    #[test]
    fn offline_and_queue_transitions_are_idempotent() {
        let mut store = fixture();
        store.doc["Tickets"][1]["QueueOrder"] = 500.into();
        for _ in 0..2 {
            let saved = call(&mut store, PERSONAL, json!({"offline":true,"queued":true})).unwrap();
            assert_eq!(saved.result["queueOrder"], 499);
        }
        let saved = call(
            &mut store,
            PERSONAL,
            json!({"offline":false,"queued":false}),
        )
        .unwrap();
        assert!(saved.result["queueOrder"].is_null());
        assert_eq!(store.cache, [true, false]);
    }
}
