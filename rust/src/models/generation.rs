//! Effective settings from RelaisGenerationSettings, without running a model.
//! Keep choices local to a turn. In particular a decision must not inherit the
//! writer's temperature or the sampling parameters of a different mode.
use serde::{Deserialize, Serialize};

#[derive(Clone, Copy, PartialEq, Eq)]
pub(super) enum Preset {
    Distilled4,
    Distilled9,
    Qwen4,
    Measured,
    GraniteMicro,
    Granite,
    Gemma,
    LegacyThinking,
    LegacyDirect,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Profile {
    pub thinking: String,
    pub temperature: f64,
    pub top_p: f64,
    pub top_k: u32,
    pub min_p: f64,
    pub presence_penalty: f64,
    pub repeat_penalty: f64,
    pub thought_tokens: u32,
    pub seed: u32,
    pub qwen4: bool,
}

#[derive(Debug, Serialize, Deserialize, PartialEq)]
pub struct Turn {
    pub tickets: String,
    pub writing: Profile,
    pub planning: Profile,
    pub copying: Profile,
    pub decision: Profile,
    pub review: Profile,
}

impl Profile {
    fn greedy(mut self) -> Self {
        self.temperature = 0.0;
        self.presence_penalty = 0.0;
        self.repeat_penalty = 1.0;
        self
    }
}

impl Preset {
    fn profile(self, mode: &str, temperature: Option<f64>, reasoning: &str) -> Profile {
        use Preset::*;
        let thinking = match (self, mode) {
            (LegacyDirect | Distilled4 | GraniteMicro | Gemma, _) => "off",
            (Qwen4 | Measured, "auto") => "off",
            (_, "auto") => match reasoning {
                "fast" => "off",
                "deep" => "high",
                _ => "low",
            },
            _ => mode,
        };
        let thought_tokens = match (self, thinking) {
            (LegacyThinking, "low") => 80,
            (LegacyThinking, "high") => 256,
            (LegacyThinking, "xhigh") => 512,
            (_, "low") => 128,
            (_, "high") => 512,
            (_, "xhigh") => 1024,
            _ => 0,
        };
        // Application defaults, including the measured direct-answer overrides.
        let (default_temperature, top_p, top_k, presence_penalty) = match self {
            LegacyDirect | LegacyThinking | GraniteMicro => (0.0, 1.0, 40, 0.0),
            Granite => (1.0, 0.95, 40, 0.0),
            Gemma => (0.3, 0.95, 64, 0.0),
            Measured if thinking == "off" => (0.3, 0.9, 20, 0.0),
            _ if thinking == "off" => (0.3, 0.8, 20, 0.0),
            Qwen4 => (1.0, 0.95, 20, 0.0),
            Distilled9 => (0.6, 0.95, 20, 1.5),
            _ => (1.0, 0.95, 20, 1.5),
        };
        Profile {
            thinking: thinking.into(),
            temperature: temperature.unwrap_or(default_temperature),
            top_p,
            top_k,
            min_p: 0.0,
            presence_penalty,
            repeat_penalty: 1.0,
            thought_tokens,
            seed: u32::MAX,
            qwen4: self == Qwen4,
        }
    }
}

pub fn resolve(
    id: &str,
    thinking: &str,
    temperature: Option<f64>,
    reasoning: &str,
) -> Result<Turn, &'static str> {
    if !matches!(reasoning, "fast" | "balanced" | "deep") {
        return Err("Choisissez fast, balanced ou deep.");
    }
    let (_, preset) = super::model(id).ok_or("Modèle absent du catalogue Relais.")?;
    let normalized = thinking.trim().to_ascii_lowercase();
    let mode = match normalized.as_str() {
        "" => "auto",
        m @ ("auto" | "off" | "low" | "high" | "xhigh") => m,
        _ => return Err("Mode de réflexion inconnu."),
    };
    if temperature.is_some_and(|v| !(0.0..=2.0).contains(&v)) {
        return Err("La température doit être comprise entre 0 et 2.");
    }
    // Ticket review follows the user's original choice, even for direct replies.
    let tickets = match (preset, mode) {
        (Preset::Qwen4, "high" | "xhigh") => "all",
        (Preset::Qwen4, "auto" | "low") => "doubt",
        _ => "none",
    };
    let writing = preset.profile(mode, temperature, reasoning);
    let planning = if writing.thinking == "off" {
        writing.clone().greedy()
    } else {
        writing.clone()
    };
    let mut copying = if mode == "auto" {
        preset.profile("off", temperature, reasoning)
    } else {
        writing.clone()
    };
    if temperature.is_none() && copying.thinking == "off" {
        copying = copying.greedy();
    }
    Ok(Turn {
        tickets: tickets.into(),
        writing,
        planning,
        copying,
        decision: preset.profile("off", None, reasoning).greedy(),
        review: preset.profile("high", None, reasoning).greedy(),
    })
}
