//! CloseHandshake.cs and the slow-save warning in MainForm.cs. The host
//! supplies fresh random bytes and arms a timer. Time alone never approves.

use super::OperationError;
use serde_json::{Value, json};
use std::time::Duration;

pub const CLOSE_DELAY: Duration = Duration::from_secs(15);

#[derive(Default)]
pub struct CloseHandshake {
    token: Option<String>,
    delayed: bool,
    ready: bool,
}

impl CloseHandshake {
    pub fn ready(&self) -> bool {
        self.ready
    }

    /// Supply fresh OS randomness for every request. Publish the returned
    /// token as app.beforeClose data {token} and arm CLOSE_DELAY for that token.
    pub fn request(&mut self, mut random: [u8; 16]) -> Option<String> {
        if self.ready || (self.token.is_some() && !self.delayed) {
            return None;
        }
        // Equivalent to Guid.NewGuid().ToString("N") (UUID v4).
        random[6] = (random[6] & 0x0f) | 0x40;
        random[8] = (random[8] & 0x3f) | 0x80;
        let token = format!("{:032x}", u128::from_be_bytes(random));
        if self.token.as_ref() == Some(&token) {
            return None;
        }
        self.delayed = false;
        self.token = Some(token.clone());
        Some(token)
    }

    /// Publish app.closeDelayed {token} only on true. A late reply to this
    /// token is still valid until the user actually requests another close.
    pub fn mark_delayed(&mut self, token: &str) -> bool {
        if self.token.as_deref() != Some(token) || self.delayed {
            return false;
        }
        self.delayed = true;
        true
    }

    pub fn try_reply(&mut self, token: Option<&str>, allow: bool) -> bool {
        if self.token.is_none() || self.token.as_deref() != token {
            return false;
        }
        self.token = None;
        self.delayed = false;
        self.ready = allow;
        true
    }

    /// Handler for the explicitly registered app.closeReady operation.
    pub fn close_ready(&mut self, args: &Value) -> Result<Value, OperationError> {
        let expired = "Cette demande de fermeture a expiré.";
        let allow = args
            .get("allow")
            .and_then(Value::as_bool)
            .ok_or(OperationError::Failed(expired))?;
        if !self.try_reply(args.get("token").and_then(Value::as_str), allow) {
            return Err(OperationError::Failed(expired));
        }
        Ok(json!({"closing": allow}))
    }

    pub fn reset(&mut self) {
        *self = Self::default();
    }
}
