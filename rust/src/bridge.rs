//! Local WebView2 message boundary (Desktop/MainForm.cs, Runtime/WebBridge.cs,
//! web/js/bridge.js). The source must come from WebView2, never from the payload.

mod close;
mod session;
pub(crate) mod strict;
/// Duplicate-safe document decoder for the native settings importer.
/// Apply the same key rules as the bridge, with the smaller deployment depth.
pub fn configuration_document(text: &str) -> Option<serde_json::Value> {
    if text.len() > 8 * 1024 * 1024 {
        return None;
    }
    strict::parse_with_depth(text, 32)
}

pub use close::{CLOSE_DELAY, CloseHandshake};
pub use session::{Admission, Cancellation, PendingCall, WebBridge};

use serde::Serialize;
use serde_json::{Value, json};

pub const MAX_MESSAGE_CHARACTERS: usize = 4 * 1024 * 1024;
pub const MAX_RESULT_CHARACTERS: usize = 32 * 1024 * 1024;
pub const MAX_PENDING: usize = 32;
const MAX_DEPTH: usize = 48;

/// WebView2 emits absolute, canonical URLs. Compare the entire authority so
/// userinfo, host suffixes and non-default ports can't pass the local gate.
pub fn is_local(source: &str) -> bool {
    let Some((scheme, rest)) = source.split_once("://") else {
        return false;
    };
    let authority = rest.split(['/', '?', '#']).next().unwrap_or_default();
    scheme.eq_ignore_ascii_case("https")
        && (authority.eq_ignore_ascii_case("glpi-pilot.local")
            || authority.eq_ignore_ascii_case("glpi-pilot.local:443"))
        && !source
            .chars()
            .any(|c| c == '\\' || c.is_control() || c.is_whitespace())
}

#[derive(Debug, PartialEq, Serialize)]
#[serde(tag = "type")]
pub enum Request {
    #[serde(rename = "cancel")]
    Cancel { id: String },
    #[serde(untagged)]
    Call { id: String, op: String, args: Value },
}

#[derive(Debug, PartialEq)]
pub enum Rejection {
    ForeignSource,
    InvalidMessage,
    InvalidRequest { id: String, message: &'static str },
    DuplicateRequest,
}

impl Rejection {
    /// A duplicate must not settle the original promise. Likewise, a malformed
    /// document has no trustworthy ID, even when it contains an "id" field.
    pub fn reply(&self) -> Option<String> {
        let code = match self {
            Self::ForeignSource => return None,
            Self::InvalidRequest { id, message } => {
                return Some(failure(id, "INVALID_REQUEST", message));
            }
            Self::InvalidMessage => "INVALID_REQUEST",
            Self::DuplicateRequest => "DUPLICATE_REQUEST",
        };
        Some(json!({"type":"event", "name":"bridge.rejected", "data":{"code":code}}).to_string())
    }
}

/// Parse and validate against the exact, case-sensitive operations registered by the host.
pub fn parse_request(source: &str, json: &str, operations: &[&str]) -> Result<Request, Rejection> {
    use Rejection::{ForeignSource, InvalidMessage, InvalidRequest};
    if !is_local(source) {
        return Err(ForeignSource);
    }
    // .NET string.Length counts UTF-16 code units, not UTF-8 bytes.
    if json.len() > MAX_MESSAGE_CHARACTERS
        && json.encode_utf16().nth(MAX_MESSAGE_CHARACTERS).is_some()
    {
        return Err(InvalidMessage);
    }
    let Value::Object(mut root) = strict::parse(json).ok_or(InvalidMessage)? else {
        return Err(InvalidMessage);
    };
    let Some(Value::String(id)) = root.remove("id") else {
        return Err(InvalidMessage);
    };
    if !(1..=80).contains(&id.len())
        || !id
            .bytes()
            .all(|c| c.is_ascii_alphanumeric() || matches!(c, b'_' | b'-'))
    {
        return Err(InvalidMessage);
    }
    if root.get("type").and_then(Value::as_str) == Some("cancel") {
        return if root.len() == 1 {
            Ok(Request::Cancel { id })
        } else {
            Err(InvalidRequest {
                id,
                message: "Annulation invalide.",
            })
        };
    }
    if root.len() == 2
        && let Some(Value::String(op)) = root.remove("op")
        && operations.contains(&op.as_str())
        && let Some(args @ Value::Object(_)) = root.remove("args")
    {
        return Ok(Request::Call { id, op, args });
    }
    Err(InvalidRequest {
        id,
        message: "Opération inconnue ou paramètres invalides.",
    })
}

/// Only user-facing literals are admitted here. Never forward a raw backend
/// error, a stack trace or an untrusted request body to the page.
#[derive(Debug, PartialEq)]
pub enum OperationError {
    Cancelled,
    Failed(&'static str),
}

fn failure(id: &str, code: &str, message: &str) -> String {
    json!({"id":id, "ok":false, "error":{"code":code, "message":message}}).to_string()
}

pub fn reply(id: &str, result: Result<Value, OperationError>) -> String {
    let encoded = result.and_then(|result| {
        let mut envelope = json!({"id":id, "ok":true});
        envelope["result"] = result;
        encode(&envelope)
    });
    match encoded {
        Ok(text) => text,
        Err(OperationError::Cancelled) => failure(id, "CANCELLED", "Opération annulée."),
        Err(OperationError::Failed(message)) => failure(id, "OPERATION_FAILED", message),
    }
}

/// The host owns the event registry and must only supply public event data.
/// Post the result as JSON, never as JavaScript.
pub fn event(name: &str, data: Value) -> Result<String, OperationError> {
    let mut envelope = json!({"type":"event", "name":name});
    envelope["data"] = data;
    encode(&envelope)
}

fn encode(value: &Value) -> Result<String, OperationError> {
    fn within_depth(value: &Value, remaining: usize) -> bool {
        match value {
            Value::Object(map) => {
                remaining > 0 && map.values().all(|v| within_depth(v, remaining - 1))
            }
            Value::Array(items) => {
                remaining > 0 && items.iter().all(|v| within_depth(v, remaining - 1))
            }
            _ => true,
        }
    }
    if !within_depth(value, MAX_DEPTH) {
        return Err(OperationError::Failed("Résultat JSON trop profond."));
    }
    let json = value.to_string();
    if json.len() > MAX_RESULT_CHARACTERS
        && json.encode_utf16().nth(MAX_RESULT_CHARACTERS).is_some()
    {
        return Err(OperationError::Failed(
            "Résultat trop volumineux. Réduisez le périmètre ou utilisez un export.",
        ));
    }
    Ok(json)
}

#[cfg(test)]
mod tests;
