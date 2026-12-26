//! Read numeric llama.cpp timings. Never return diagnostics or request text.
use regex::bytes::Regex;
use serde::{Deserialize, Serialize};
use std::io::{self, BufRead, Read};
use std::sync::LazyLock;

#[derive(Debug, Default, PartialEq, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Measurement {
    pub load_ms: f64,
    pub prompt_tokens: i32,
    pub prompt_ms: f64,
    pub generated_tokens: i32,
    pub generation_ms: f64,
    pub overhead_ms: f64,
}

const PREFIX: &str = r"\A(?:[0-9]{1,6}\.[0-9]{2}\.[0-9]{3}\.[0-9]{3} [IWED] )?(?:common_perf_print|llama_perf_context_print):";
const NUMBER: &str = r"[0-9]+(?:\.[0-9]+)?";
static LOAD: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(&format!(r"{PREFIX} +load time = +({NUMBER}) ms\r?\z")).unwrap());
fn timing(label: &str, unit: &str) -> Regex {
    let derived = format!(r"-?(?:{NUMBER}|nan(?:\(ind\))?|inf)");
    Regex::new(&format!(
        r"{PREFIX}{label} time = +({NUMBER}) ms / +([0-9]+) {unit}\( *{derived} ms per token, +{derived} tokens per second\)\r?\z"
    )).unwrap()
}
static PROMPT: LazyLock<Regex> = LazyLock::new(|| timing(" prompt eval", "tokens "));
static GENERATION: LazyLock<Regex> = LazyLock::new(|| timing(" +eval", "runs +"));

impl Measurement {
    /// The load timer overlaps the prompt. Only subtract the disjoint stages.
    /// A live child supplies the elapsed time after the diagnostics pipe closes.
    pub fn finish(&mut self, total_ms: f64) {
        if self.prompt_ms + self.generation_ms > 0.0 {
            let overhead = (total_ms - self.prompt_ms - self.generation_ms).max(0.0);
            self.overhead_ms = if overhead < 1e16 {
                (overhead * 10.0).round_ties_even() / 10.0
            } else {
                overhead
            };
        }
    }

    fn accept(&mut self, line: &[u8]) {
        if let Some(c) = LOAD.captures(line) {
            self.load_ms = number(&c[1]);
        } else if let Some(c) = PROMPT.captures(line) {
            self.prompt_ms = number(&c[1]);
            self.prompt_tokens = count(&c[2]);
        } else if let Some(c) = GENERATION.captures(line) {
            self.generation_ms = number(&c[1]);
            self.generated_tokens = count(&c[2]);
        }
    }
}

fn number(bytes: &[u8]) -> f64 {
    std::str::from_utf8(bytes)
        .ok()
        .and_then(|s| s.parse::<f64>().ok())
        .filter(|v| v.is_finite())
        .unwrap_or_default()
}
fn count(bytes: &[u8]) -> i32 {
    std::str::from_utf8(bytes)
        .ok()
        .and_then(|s| s.parse().ok())
        .unwrap_or_default()
}

pub fn measure(mut input: impl BufRead, total_ms: f64) -> io::Result<Measurement> {
    if !total_ms.is_finite() || total_ms < 0.0 {
        return Err(io::Error::new(
            io::ErrorKind::InvalidInput,
            "Durée du moteur invalide.",
        ));
    }
    // All accepted lines are ASCII. Allow a UTF-8 BOM only at the start of the stream.
    const LIMIT: usize = 240;
    const BUFFER: usize = LIMIT + 3 + 1; // BOM and newline
    let mut line = Vec::with_capacity(BUFFER);
    let mut first = true;
    let mut result = Measurement::default();
    while input
        .by_ref()
        .take(BUFFER as u64)
        .read_until(b'\n', &mut line)?
        > 0
    {
        if line.len() == BUFFER && !line.ends_with(b"\n") {
            // Discard the whole line, including a possible valid-looking suffix.
            input.skip_until(b'\n')?;
        } else {
            let raw = line.strip_suffix(b"\n").unwrap_or(&line);
            let raw = if first {
                raw.strip_prefix(b"\xef\xbb\xbf").unwrap_or(raw)
            } else {
                raw
            };
            if !raw.is_empty() && raw.len() <= LIMIT {
                result.accept(raw);
            }
        }
        line.clear();
        first = false;
    }
    result.finish(total_ms);
    Ok(result)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::BufReader;

    #[test]
    fn a_long_diagnostic_never_becomes_a_measure() {
        let load = "common_perf_print: load time = 3 ms";
        let exact = load.replace(": ", &format!(":{}", " ".repeat(241 - load.len())));
        assert_eq!(exact.len(), 240);
        let data = format!(
            "\u{feff}{exact}\n{}{}\n {}",
            "x".repeat(1 << 20),
            load.replace("3 ms", "99 ms"),
            exact.replace("3 ms", "1 ms")
        );
        let result = measure(BufReader::with_capacity(2, data.as_bytes()), 25.0).unwrap();
        assert_eq!(
            result,
            Measurement {
                load_ms: 3.0,
                ..Default::default()
            }
        );
        let over = exact.replace(": ", ":  ");
        assert_eq!(
            measure(over.as_bytes(), 10.0).unwrap(),
            Measurement::default()
        );
    }

    #[test]
    fn overhead_rounds_ties_to_even_and_never_goes_negative() {
        let input = b"common_perf_print: eval time = 10 ms / 1 runs (10 ms per token, 100 tokens per second)";
        for (total, expected) in [(12.25, 2.2), (12.75, 2.8), (9.0, 0.0)] {
            assert_eq!(
                measure(input.as_slice(), total).unwrap().overhead_ms,
                expected
            );
        }
    }

    #[test]
    fn invalid_bytes_do_not_hide_the_next_measure() {
        let input =
            b"\xff\ncommon_perf_print: load time = 25 ms\r\ncommon_perf_print: load time = 5 ms";
        assert_eq!(measure(input.as_slice(), 50.0).unwrap().load_ms, 5.0);
        for duration in [-1.0, f64::INFINITY, f64::NAN] {
            assert!(measure(io::empty(), duration).is_err());
        }
    }
}
