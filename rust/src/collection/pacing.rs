//! One mutable pacer per explicit acquisition. Manual consultation has no
//! pacer. The exclusive borrow serializes navigation admissions.

use super::{LibraryCollectionOptions, TimeZones};
use std::time::Duration;

/// Elapsed time is monotonic since entering this acquisition. Waiting must
/// observe cancellation. Verification checks the lease again after a pause.
pub trait PacingHost {
    type Error;
    fn elapsed(&self) -> Duration;
    fn check_cancelled(&self) -> Result<(), Self::Error>;
    fn is_cancellation(error: &Self::Error) -> bool;
    fn wait(&mut self, delay: Duration) -> Result<(), Self::Error>;
    fn verify(&mut self) -> Result<(), Self::Error>;
    fn progress(&mut self, _requests: u64, _delay: Duration) {}
}

pub struct LibraryCollectionPacer {
    options: LibraryCollectionOptions,
    last_start: Option<Duration>,
    slow_reads: u32,
    extra_ms: u64,
    requests: u64,
    waited: Duration,
}

impl LibraryCollectionPacer {
    pub fn enter(
        options: &LibraryCollectionOptions,
        zones: &impl TimeZones,
    ) -> Result<Self, &'static str> {
        options.validate(zones)?;
        Ok(Self {
            options: options.clone(),
            last_start: None,
            slow_reads: 0,
            extra_ms: 0,
            requests: 0,
            waited: Duration::ZERO,
        })
    }

    pub fn work_seconds(&self, host: &impl PacingHost) -> f64 {
        host.elapsed().saturating_sub(self.waited).as_secs_f64()
    }

    pub fn requests(&self) -> u64 {
        self.requests
    }

    pub fn before_navigation<H: PacingHost>(&mut self, host: &mut H) -> Result<(), H::Error> {
        host.check_cancelled()?;
        let mut gap = Duration::from_millis(self.options.delay_milliseconds as u64);
        if self.requests > 0 && self.requests.is_multiple_of(self.options.batch_size as u64) {
            gap += Duration::from_secs(self.options.batch_pause_seconds as u64);
        }
        let remaining = self.last_start.map_or(Duration::ZERO, |last| {
            gap.saturating_sub(host.elapsed().saturating_sub(last))
        });
        let delay = remaining + Duration::from_millis(self.extra_ms);
        if !delay.is_zero() {
            host.progress(self.requests, delay);
            let start = host.elapsed();
            host.wait(delay)?;
            self.waited += host.elapsed().saturating_sub(start);
        }
        host.verify()?;
        host.check_cancelled()?;
        self.last_start = Some(host.elapsed());
        self.requests += 1;
        host.progress(self.requests, Duration::ZERO);
        Ok(())
    }

    pub fn read_detail<T, H: PacingHost>(
        &mut self,
        host: &mut H,
        read: impl FnOnce(&mut Self, &mut H) -> Result<T, H::Error>,
    ) -> Result<T, H::Error> {
        let start = host.elapsed();
        let result = read(self, host);
        let slow = match &result {
            Err(error) if H::is_cancellation(error) => return result,
            Err(_) => true,
            Ok(_) => {
                host.elapsed()
                    .saturating_sub(start.max(self.last_start.unwrap_or_default()))
                    >= Duration::from_secs(5)
            }
        };
        self.slow_reads = if slow {
            self.slow_reads.saturating_add(1)
        } else {
            0
        };
        if result.is_err() || self.slow_reads >= 2 {
            self.extra_ms = (self.extra_ms * 2).clamp(1000, 30000);
        } else if !slow {
            self.extra_ms = if self.extra_ms > 500 {
                self.extra_ms / 2
            } else {
                0
            };
        }
        result
    }
}
