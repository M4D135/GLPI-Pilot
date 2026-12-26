//! Prepare an offline llama-completion invocation without starting a process.
use super::generation;
pub use super::measure::{Measurement, measure};
use serde::Deserialize;

pub fn threads_for(processors: u32, shared: bool) -> u32 {
    if shared {
        (processors / 2).clamp(1, 6)
    } else {
        processors.saturating_sub(1).clamp(1, 8)
    }
}

#[derive(Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Overrides {
    pub threads: Option<u32>,
    pub batch_threads: Option<u32>,
    pub batch: Option<u32>,
    pub micro_batch: Option<u32>,
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Plan {
    pub model: String,
    pub mode: String,
    pub depth: String,
    pub temperature: Option<f64>,
    pub processors: u32,
    pub shared: bool,
    #[serde(default)]
    pub graphics: bool,
    #[serde(default)]
    pub tiles: bool,
    #[serde(default)]
    pub draft: bool,
    pub tokens: u32,
    pub tuning: Option<Overrides>,
}

struct Tuning {
    threads: u32,
    batch_threads: Option<u32>,
    batch: u32,
    micro_batch: u32,
}

impl Plan {
    fn tuning(&self) -> Result<Tuning, &'static str> {
        if self.processors == 0 {
            return Err("Indiquez au moins un processeur logique.");
        }
        let threads = threads_for(self.processors, self.shared);
        if let Some(trial) = &self.tuning {
            let threads = trial.threads.unwrap_or(threads);
            let batch_threads = trial.batch_threads.unwrap_or(threads);
            let batch = trial.batch.unwrap_or(256);
            let micro_batch = trial.micro_batch.unwrap_or(batch.min(128));
            if !(1..=64).contains(&threads) || !(1..=64).contains(&batch_threads) {
                return Err("Nombre de threads hors limites (1 à 64).");
            }
            if !(32..=4096).contains(&batch) || !(32..=batch).contains(&micro_batch) {
                return Err("Lot ou sous-lot invalide (32 ≤ sous-lot ≤ lot ≤ 4096).");
            }
            Ok(Tuning {
                threads,
                batch_threads: Some(batch_threads),
                batch,
                micro_batch,
            })
        } else if self.graphics {
            let threads = threads.min(4);
            Ok(Tuning {
                threads,
                batch_threads: Some(threads),
                batch: 512,
                micro_batch: 512,
            })
        } else {
            Ok(Tuning {
                threads,
                batch_threads: None,
                batch: 256,
                micro_batch: 128,
            })
        }
    }

    /// Return discrete arguments, never a shell command. The caller supplies the
    /// file names and instructions only after validating their own source.
    pub fn arguments(
        &self,
        weights: &str,
        instructions: &str,
        prompt_path: &str,
    ) -> Result<Vec<String>, &'static str> {
        if !(1..=4096).contains(&self.tokens) {
            return Err("Le budget de génération doit être compris entre 1 et 4096.");
        }
        let tuning = self.tuning()?;
        let profile =
            generation::resolve(&self.model, &self.mode, self.temperature, &self.depth)?.writing;
        let mut args = vec![
            "-m",
            weights,
            "--offline",
            "--conversation",
            "--single-turn",
            "--simple-io",
            "--no-display-prompt",
            "--no-escape",
            "--no-warmup",
            "-c",
            "4096",
        ]
        .into_iter()
        .map(String::from)
        .collect::<Vec<_>>();
        let mut pair = |flag: &str, value: String| args.extend([flag.into(), value]);
        pair("-b", tuning.batch.to_string());
        pair("-ub", tuning.micro_batch.to_string());
        pair("-n", self.tokens.to_string());
        pair("--temp", number(profile.temperature));
        pair(
            "--samplers",
            "penalties;top_k;top_p;min_p;temperature".into(),
        );
        pair("--top-k", profile.top_k.to_string());
        pair("--top-p", number(profile.top_p));
        pair("--min-p", number(profile.min_p));
        pair("--presence-penalty", number(profile.presence_penalty));
        pair("--repeat-penalty", number(profile.repeat_penalty));
        pair("--repeat-last-n", "64".into());
        pair("--seed", profile.seed.to_string());
        pair("-ngl", if self.graphics { "auto" } else { "0" }.into());
        pair("-t", tuning.threads.to_string());
        if let Some(batch_threads) = tuning.batch_threads {
            pair("-tb", batch_threads.to_string());
        }
        pair("-sys", instructions.into());
        pair("-f", prompt_path.into());
        if self.tiles {
            args.push("--no-repack".into());
        }
        if let Some(template) = self.template(&profile) {
            args.extend(["--jinja".into(), "--chat-template".into(), template]);
        }
        if self.draft {
            args.extend(["--reverse-prompt".into(), "</think>".into()]);
        }
        Ok(args)
    }

    fn template(&self, profile: &generation::Profile) -> Option<String> {
        const CHAT: &str = r"{% for m in messages %}{{ '<|im_start|>' + m.role + '\n' + m.content + '<|im_end|>\n' }}{% endfor %}{% if add_generation_prompt %}{{ '<|im_start|>assistant\n' }}";
        const GEMMA: &str = r"{% for m in messages %}{{ '<|turn>' + m.role + '\n' + m.content + '<turn|>\n' }}{% endfor %}{% if add_generation_prompt %}{{ '<|turn>model\n' }}";
        // Only fixed catalogue values and validated reasoning modes enter the template.
        let mut template = String::new();
        let (body, suffix) = match self.model.as_str() {
            "qwen3-4b-instruct-2507" | "granite-4.0-micro" => return None,
            "gemma-4-e4b" => (GEMMA, ""),
            "gemma-4-12b" | "gemma-4-26b-a4b" => (GEMMA, r"<|channel>thought\n<channel|>"),
            "granite-4.2-8b" if !self.draft => (CHAT, "<think></think>"),
            _ if profile.qwen4 => {
                let effort = match (self.draft, profile.thinking.as_str()) {
                    (false, _) => "off",
                    (true, "off") => "high",
                    (true, mode) => mode,
                };
                template.push_str(r"{{ '<|im_start|>system\nReasoning effort is set to ");
                template.push_str(effort);
                template.push_str(r".<|im_end|>\n' }}");
                (
                    CHAT,
                    if self.draft {
                        "<think>"
                    } else {
                        "<think></think>"
                    },
                )
            }
            _ if self.draft => (CHAT, r"<think>\n"),
            _ => (CHAT, r"<think>\n\n</think>\n\n"),
        };
        template.push_str(body);
        template.push_str("{{ '");
        template.push_str(suffix);
        template.push_str("' }}{% endif %}");
        Some(template)
    }
}

// .NET's invariant "R" format switches to e.g. 1E-05 below 0.0001.
fn number(value: f64) -> String {
    if value != 0.0 && value.abs() < 0.0001 {
        let text = format!("{value:E}");
        let (mantissa, exponent) = text.split_once("E-").unwrap();
        format!("{mantissa}E-{exponent:0>2}")
    } else {
        value.to_string()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn example() -> Plan {
        Plan {
            model: "gemma-4-e4b".into(),
            mode: "auto".into(),
            depth: "balanced".into(),
            temperature: None,
            processors: 8,
            shared: false,
            graphics: false,
            tiles: false,
            draft: false,
            tokens: 256,
            tuning: None,
        }
    }

    #[test]
    fn temperatures_keep_the_invariant_exponent_format() {
        assert_eq!(number(-0.0), "-0");
        assert_eq!(number(0.0001), "0.0001");
        assert_eq!(number(0.00001), "1E-05");
        assert_eq!(number(1.25e-100), "1.25E-100");
    }

    #[test]
    fn cpu_and_override_do_not_share_a_batch_setting() {
        let mut plan = example();
        let args = plan
            .arguments("poids.gguf", "deux mots", "nom composé")
            .unwrap();
        assert!(!args.iter().any(|a| a == "-tb"));
        assert!(args.windows(2).any(|p| p == ["-t", "7"]));
        assert!(
            args.windows(4)
                .any(|p| p == ["-sys", "deux mots", "-f", "nom composé"])
        );
        plan.tuning = Some(Overrides {
            batch: Some(32),
            threads: Some(64),
            ..Default::default()
        });
        let tuned = plan.tuning().unwrap();
        assert_eq!(
            (
                tuned.threads,
                tuned.batch_threads,
                tuned.batch,
                tuned.micro_batch
            ),
            (64, Some(64), 32, 32)
        );
    }

    #[test]
    fn reject_invalid_settings_before_building_arguments() {
        for invalid in [
            r#"{"threads":0}"#,
            r#"{"threads":65}"#,
            r#"{"batchThreads":0}"#,
            r#"{"batchThreads":65}"#,
            r#"{"batch":31}"#,
            r#"{"batch":4097}"#,
            r#"{"microBatch":31}"#,
            r#"{"batch":256,"microBatch":512}"#,
        ] {
            let mut plan = example();
            plan.tuning = Some(serde_json::from_str(invalid).unwrap());
            assert!(plan.arguments("w", "s", "p").is_err());
        }
        for plan in [
            Plan {
                processors: 0,
                ..example()
            },
            Plan {
                tokens: 0,
                ..example()
            },
            Plan {
                tokens: 4097,
                ..example()
            },
            Plan {
                depth: "inconnu".into(),
                ..example()
            },
        ] {
            assert!(plan.arguments("w", "s", "p").is_err());
        }
    }
}
