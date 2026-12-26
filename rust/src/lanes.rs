//! Session admission rules from Runtime/OperationLanes.cs.
pub mod policy;

use std::collections::VecDeque;
use std::future::{Future, poll_fn};
use std::sync::{Arc, Mutex};
use std::task::{Poll, Waker};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Lane {
    Exclusive,
    Beside,
    Question,
}

/// Clones share a session. Requests queue at the call site, before the first poll.
#[derive(Clone, Default)]
pub struct OperationLanes(Arc<Mutex<State>>);

#[derive(Default)]
struct State {
    waiting: VecDeque<Waiter>,
    running: Option<Lane>,
    question: bool,
}

struct Waiter {
    id: Arc<()>,
    lane: Lane,
    barrier: bool,
    waker: Option<Waker>,
}

/// Keep this guard alive through the operation, including its suspension points.
#[must_use = "dropping the turn releases the lane"]
pub struct Turn {
    lanes: OperationLanes,
    id: Arc<()>,
    lane: Lane,
}

impl OperationLanes {
    pub fn new() -> Self {
        Self::default()
    }

    /// A waiting barrier prevents later requests from overtaking a session change.
    /// Dropping the future cancels even a reservation granted since the last poll.
    pub fn enter(&self, lane: Lane, barrier: bool) -> impl Future<Output = Turn> + use<> {
        self.enqueue(lane, barrier, false).unwrap().wait()
    }

    /// A question must be able to finish a shared document change ahead of
    /// operations waiting for its end. An exclusive operation already owns it.
    pub fn join(&self) -> impl Future<Output = Option<Turn>> + use<> {
        let turn = self.enqueue(Lane::Beside, false, true);
        async move {
            match turn {
                Some(turn) => Some(turn.wait().await),
                None => None,
            }
        }
    }

    fn enqueue(&self, lane: Lane, barrier: bool, join: bool) -> Option<Turn> {
        let mut state = self.0.lock().unwrap();
        if join && state.running == Some(Lane::Exclusive) {
            return None;
        }
        let turn = Turn {
            lanes: self.clone(),
            id: Arc::new(()),
            lane,
        };
        let waiter = Waiter {
            id: turn.id.clone(),
            lane,
            barrier,
            waker: None,
        };
        if join {
            state.waiting.push_front(waiter);
        } else {
            state.waiting.push_back(waiter);
        }
        let ready = state.admit();
        drop(state);
        for waker in ready {
            waker.wake();
        }
        Some(turn)
    }
}

impl State {
    fn position(&self, id: &Arc<()>) -> Option<usize> {
        self.waiting.iter().position(|w| Arc::ptr_eq(&w.id, id))
    }

    fn can_start(&self, lane: Lane) -> bool {
        match lane {
            Lane::Question => !self.question && self.running != Some(Lane::Exclusive),
            Lane::Beside => self.running.is_none(),
            Lane::Exclusive => self.running.is_none() && !self.question,
        }
    }

    // Reserve all admissible turns under the lock. Wake their tasks only after
    // unlocking: the executor may immediately poll or cancel another request.
    fn admit(&mut self) -> Vec<Waker> {
        let mut ready = Vec::new();
        let mut index = 0;
        while let Some(waiter) = self.waiting.get(index) {
            if self.can_start(waiter.lane) {
                let admitted = self.waiting.remove(index).unwrap();
                if admitted.lane == Lane::Question {
                    self.question = true;
                } else {
                    self.running = Some(admitted.lane);
                }
                if let Some(waker) = admitted.waker {
                    ready.push(waker);
                }
            } else if !self.question || waiter.barrier || waiter.lane == Lane::Beside {
                break;
            } else {
                index += 1;
            }
        }
        ready
    }
}

impl Turn {
    async fn wait(self) -> Self {
        poll_fn(|cx| {
            // Clone and drop executor-owned wakers outside the session lock.
            let mut waker = Some(cx.waker().clone());
            let mut state = self.lanes.0.lock().unwrap();
            let Some(index) = state.position(&self.id) else {
                return Poll::Ready(());
            };
            std::mem::swap(&mut state.waiting[index].waker, &mut waker);
            Poll::Pending
        })
        .await;
        self
    }
}

impl Drop for Turn {
    fn drop(&mut self) {
        let mut state = self.lanes.0.lock().unwrap();
        let cancelled = if let Some(index) = state.position(&self.id) {
            state.waiting.remove(index)
        } else {
            if self.lane == Lane::Question {
                state.question = false;
            } else {
                state.running = None;
            }
            None
        };
        let ready = state.admit();
        drop(state);
        drop(cancelled);
        for waker in ready {
            waker.wake();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::{Lane::*, *};
    use std::pin::Pin;
    use std::sync::mpsc::{Sender, channel};
    use std::task::{Context, Wake};

    fn ready<F: Future>(mut request: Pin<Box<F>>) -> F::Output {
        match request
            .as_mut()
            .poll(&mut Context::from_waker(Waker::noop()))
        {
            Poll::Ready(value) => value,
            Poll::Pending => panic!("request still waiting"),
        }
    }

    fn pending<F: Future>(request: &mut Pin<Box<F>>) {
        assert!(
            request
                .as_mut()
                .poll(&mut Context::from_waker(Waker::noop()))
                .is_pending()
        );
    }

    #[test]
    fn arrival_order_ignores_poll_order_without_a_question() {
        let lanes = OperationLanes::new();
        let held = ready(Box::pin(lanes.enter(Exclusive, false)));
        let mut requests: VecDeque<_> = (0..12)
            .map(|i| Box::pin(lanes.enter(if i % 3 == 0 { Exclusive } else { Beside }, false)))
            .collect();
        requests.iter_mut().rev().for_each(pending);
        drop(held);
        while let Some(first) = requests.pop_front() {
            requests.iter_mut().for_each(pending);
            drop(ready(first));
        }
    }

    #[test]
    fn only_short_operations_pass_during_a_question_and_only_one_at_a_time() {
        let lanes = OperationLanes::new();
        let question = ready(Box::pin(lanes.enter(Question, false)));
        let mut exclusive = Box::pin(lanes.enter(Exclusive, false));
        let mut second = Box::pin(lanes.enter(Question, false));
        let first = ready(Box::pin(lanes.enter(Beside, false)));
        let mut next = Box::pin(lanes.enter(Beside, false));
        pending(&mut next);
        pending(&mut exclusive);
        pending(&mut second);
        drop(first);
        let next = ready(next);
        drop(question);
        pending(&mut exclusive);
        pending(&mut second);
        drop(next);
        let exclusive = ready(exclusive);
        pending(&mut second);
        drop(exclusive);
        drop(ready(second));
    }

    #[test]
    fn a_question_can_join_a_short_operation_but_cannot_jump_its_queue() {
        let lanes = OperationLanes::new();
        let first = ready(Box::pin(lanes.enter(Beside, false)));
        let next = Box::pin(lanes.enter(Beside, false));
        let mut question = Box::pin(lanes.enter(Question, false));
        pending(&mut question);
        drop(first);
        let _question = ready(question);
        let _next = ready(next);
    }

    #[test]
    fn session_barrier_stops_reads_but_allows_the_current_question_to_finish() {
        let lanes = OperationLanes::new();
        let question = ready(Box::pin(lanes.enter(Question, false)));
        let short = ready(Box::pin(lanes.enter(Beside, false)));
        let mut change = Box::pin(lanes.enter(Exclusive, true));
        let mut read = Box::pin(lanes.enter(Beside, false));
        let mut join = Box::pin(lanes.join());
        let mut abandoned = Box::pin(lanes.join());
        pending(&mut abandoned);
        pending(&mut join);
        drop(abandoned);
        drop(short);
        let joined = ready(join).unwrap();
        pending(&mut change);
        pending(&mut read);
        drop(joined);
        pending(&mut read);
        drop(question);
        let change = ready(change);
        assert!(ready(Box::pin(lanes.join())).is_none());
        pending(&mut read);
        drop(change);
        drop(ready(read));
    }

    struct Notify(usize, Sender<usize>);

    impl Wake for Notify {
        fn wake(self: Arc<Self>) {
            self.1.send(self.0).unwrap();
        }
    }

    fn register<F: Future>(request: &mut Pin<Box<F>>, id: usize, sender: &Sender<usize>) {
        let waker = Waker::from(Arc::new(Notify(id, sender.clone())));
        assert!(
            request
                .as_mut()
                .poll(&mut Context::from_waker(&waker))
                .is_pending()
        );
    }

    #[test]
    fn cancellation_of_a_barrier_wakes_only_the_latest_registered_task() {
        let lanes = OperationLanes::new();
        let _question = ready(Box::pin(lanes.enter(Question, false)));
        let barrier = lanes.enter(Exclusive, true);
        let mut read = Box::pin(lanes.enter(Beside, false));
        let (tx, rx) = channel();
        register(&mut read, 1, &tx);
        register(&mut read, 2, &tx);
        drop(barrier);
        assert_eq!(rx.try_iter().collect::<Vec<_>>(), [2]);
        drop(ready(read));
    }

    #[test]
    fn cancellation_releases_a_granted_reservation_even_before_its_next_poll() {
        let lanes = OperationLanes::new();
        let first = lanes.enter(Exclusive, false);
        let mut abandoned = Box::pin(lanes.enter(Question, false));
        let mut last = Box::pin(lanes.enter(Exclusive, false));
        pending(&mut abandoned);
        drop(first);
        pending(&mut last);
        drop(abandoned);
        drop(ready(last));
    }

    #[test]
    fn four_thousand_requests_drain_by_wakeups_with_cancellations_and_barriers() {
        let lanes = OperationLanes::new();
        let held = ready(Box::pin(lanes.enter(Exclusive, false)));
        let (tx, rx) = channel();
        let mut requests = Vec::new();
        let mut remaining = 0;
        for id in 0..4000 {
            let lane = [Exclusive, Beside, Question, Beside, Question][id % 5];
            let mut request = Box::pin(lanes.enter(lane, id % 19 == 0));
            register(&mut request, id, &tx);
            if id % 6 == 0 {
                requests.push(None);
            } else {
                requests.push(Some((lane, request)));
                remaining += 1;
            }
        }
        drop(held);
        while remaining > 0 {
            let mut running = Vec::new();
            for id in rx.try_iter() {
                let (lane, request) = requests[id].take().unwrap();
                running.push((lane, ready(request)));
                remaining -= 1;
            }
            match running.as_slice() {
                [(Question, _)] => drop(ready(Box::pin(lanes.join())).unwrap()),
                [(_, _)] | [(Question, _), (Beside, _)] | [(Beside, _), (Question, _)] => {}
                [] => panic!("no wakeup with {remaining} requests outstanding"),
                _ => panic!("incompatible operations admitted together"),
            }
        }
        assert!(rx.try_recv().is_err());
        drop(ready(Box::pin(lanes.enter(Exclusive, false))));
    }
}
