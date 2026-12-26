//! Admission and lifecycle for one local document. The host schedules admitted
//! calls on its workers. As in PilotApplication, business lanes and permissions
//! belong to the registered executor, never to the page or the JSON parser.

use super::{MAX_PENDING, OperationError, Rejection, Request, parse_request, reply};
use serde_json::Value;
use std::collections::HashMap;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Condvar, Mutex};
use std::time::Duration;

#[derive(Clone, Default)]
pub struct Cancellation(Arc<AtomicBool>);

impl Cancellation {
    fn cancel(&self) {
        self.0.store(true, Ordering::Release);
    }

    pub fn is_cancelled(&self) -> bool {
        self.0.load(Ordering::Acquire)
    }

    pub fn check(&self) -> Result<(), OperationError> {
        if self.is_cancelled() {
            Err(OperationError::Cancelled)
        } else {
            Ok(())
        }
    }
}

#[derive(Default)]
struct State {
    disposed: bool,
    requests: HashMap<String, Cancellation>,
}

#[derive(Default)]
struct Session {
    state: Mutex<State>,
    drained: Condvar,
}

impl Session {
    fn disposed(&self) -> bool {
        self.state.lock().unwrap().disposed
    }
}

#[must_use]
pub enum Admission {
    Ignore,
    Reply(String),
    Run(PendingCall),
}

pub struct WebBridge<'a> {
    operations: &'a [&'a str],
    session: Arc<Session>,
}

impl<'a> WebBridge<'a> {
    pub fn new(operations: &'a [&'a str]) -> Self {
        Self {
            operations,
            session: Arc::default(),
        }
    }

    /// The caller supplies WebMessageReceived.Source and WebMessageAsJson.
    /// No handler runs under the admission lock, including cancellation.
    pub fn receive(&self, source: &str, json: &str) -> Admission {
        if self.session.disposed() {
            return Admission::Ignore;
        }
        let request = parse_request(source, json, self.operations);
        let mut state = self.session.state.lock().unwrap();
        if state.disposed {
            return Admission::Ignore;
        }
        let (id, op, args) = match request {
            Err(rejection) => {
                return rejection
                    .reply()
                    .map_or(Admission::Ignore, Admission::Reply);
            }
            Ok(Request::Cancel { id }) => {
                if let Some(token) = state.requests.get(&id) {
                    token.cancel();
                }
                return Admission::Ignore;
            }
            Ok(Request::Call { id, op, args }) => (id, op, args),
        };
        if state.requests.contains_key(&id) {
            return Admission::Reply(Rejection::DuplicateRequest.reply().unwrap());
        }
        let control = op == "operations.cancel";
        if state.requests.len() >= MAX_PENDING + usize::from(control) {
            let rejected = Rejection::InvalidRequest {
                id,
                message: "Trop d’opérations en attente. Patientez ou annulez l’opération en cours.",
            };
            return Admission::Reply(rejected.reply().unwrap());
        }
        if control {
            // Include accepted work that has not reached the executor yet.
            for token in state.requests.values() {
                token.cancel();
            }
        }
        let token = Cancellation::default();
        state.requests.insert(id.clone(), token.clone());
        Admission::Run(PendingCall {
            id,
            op,
            args,
            token,
            session: self.session.clone(),
        })
    }

    /// Stop both input and output on display failure or shutdown, even if a
    /// worker is still cleaning up. Returns false when cleanup outlasts 5 s.
    pub fn shutdown(&self) -> bool {
        self.stop();
        let state = self.session.state.lock().unwrap();
        let (state, _) = self
            .session
            .drained
            .wait_timeout_while(state, Duration::from_secs(5), |s| !s.requests.is_empty())
            .unwrap();
        state.requests.is_empty()
    }

    fn stop(&self) {
        let mut state = self.session.state.lock().unwrap();
        state.disposed = true;
        for token in state.requests.values() {
            token.cancel();
        }
    }

    pub fn publish(&self, name: &str, data: Value) -> Result<Option<String>, OperationError> {
        if self.session.disposed() {
            return Ok(None);
        }
        let text = super::event(name, data)?;
        Ok((!self.session.disposed()).then_some(text))
    }
}

impl Drop for WebBridge<'_> {
    fn drop(&mut self) {
        self.stop();
    }
}

/// A single-use ownership guard. The ID stays occupied through handler cleanup;
/// dropping queued work also releases it without cancelling a replacement.
pub struct PendingCall {
    id: String,
    op: String,
    args: Value,
    token: Cancellation,
    session: Arc<Session>,
}

impl PendingCall {
    /// Dispatch operations.cancel immediately, before reading another message.
    /// Its real handler must also cancel work outside WebView2 (e.g. schedules).
    pub fn operation(&self) -> &str {
        &self.op
    }

    /// The executor must observe cancellation during work and return Cancelled
    /// when interrupted. Do not report a completed mutation as cancelled.
    pub fn execute(
        self,
        handler: impl FnOnce(&str, &Value, &Cancellation) -> Result<Value, OperationError>,
    ) -> Option<String> {
        let result = self
            .token
            .check()
            .and_then(|_| handler(&self.op, &self.args, &self.token));
        if self.session.disposed() {
            return None;
        }
        let text = reply(&self.id, result);
        (!self.session.disposed()).then_some(text)
    }
}

impl Drop for PendingCall {
    fn drop(&mut self) {
        let mut state = self.session.state.lock().unwrap();
        state.requests.remove(&self.id);
        if state.requests.is_empty() {
            self.session.drained.notify_all();
        }
    }
}
