//! Interpret the generation settings before asking the local engine.
use super::*;
use glpi_pilot::models::generation;
pub(crate) fn describe(id: &str, args: &Value, user: bool) -> Local<Value> {
    let m = get(id)?;
    let mode = args
        .get("thinking")
        .map_or(Ok("auto"), |v| v.as_str().ok_or(UNKNOWN))?
        .trim()
        .to_ascii_lowercase();
    let thinking = if mode.is_empty() { "auto" } else { &mode };
    let reasoning = if user {
        "fast"
    } else {
        args.get("reasoning")
            .map_or(Ok("balanced"), |v| v.as_str().ok_or(UNKNOWN))?
    };
    let t = match &args["temperature"] {
        Value::Null => None,
        n => Some(n.as_f64().ok_or("Température numérique attendue.")?),
    };
    let turn = generation::resolve(id, thinking, t, reasoning)?;
    let profile = turn.writing;
    let status = match (id, profile.thinking.as_str()) {
        ("qwen3.5-2b", "off") => "measured-extractive",
        ("qwen3.5-9b", "off") => "measured-synthetic",
        ("qwen4-35b-a3b", "off") if t.is_none() => "measured-private",
        _ if m.current => "official-provisional",
        _ => "legacy-compatibility",
    };
    Ok(
        json!({"modelId":id,"generation":{"thinking":thinking,"effectiveThinking":profile.thinking,
  "temperature":t,"effectiveTemperature":profile.temperature,"recommendedTemperature":t.is_none(),
  "nativeEffort":profile.qwen4,"thoughtTokens":profile.thought_tokens,"defaultStatus":status,
  "sourceUrl":m.source_url,"modes":["auto","off","low","high","xhigh"],"tickets":turn.tickets}}),
    )
}
impl Host {
    pub(crate) fn generation_status(&self, args: &Value) -> Local<Value> {
        let user = self.profile.active() == Role::User;
        if !user && let Some(v) = args.get("modelId") {
            return describe(v.as_str().ok_or(UNKNOWN)?, args, false);
        }
        let base = crate::ui::model_base()?;
        let inv = inventory(&base)?;
        let choice = Choice::load(&base)?;
        let selected = choice.selected(&inv).unwrap_or(&inv.selected_id);
        describe(selected, args, user)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn published_generation_modes_and_rejections() {
        let cases: Value =
            serde_json::from_str(include_str!("../../../../../parity/assistant-status.json"))
                .unwrap();
        let rows = cases["rows"].as_array().unwrap();
        assert_eq!(rows.len(), 85);
        for row in rows {
            let id = row["id"].as_str().unwrap();
            let expected = &row["generation"];
            let args = json!({"temperature":expected["temperature"],"thinking":expected["thinking"],"reasoning":row["reasoning"]});
            // Both serializers emit JSON numbers. C# may serialize a whole
            // double as 1, whereas serde_json preserves the spelling 1.0.
            let mut numeric = expected.clone();
            numeric["effectiveTemperature"] =
                json!(expected["effectiveTemperature"].as_f64().unwrap());
            assert_eq!(
                describe(id, &args, false).unwrap()["generation"],
                numeric,
                "{id}"
            );
        }
        for bad in [
            json!({"temperature":"1.0"}),
            json!({"temperature":-0.1}),
            json!({"temperature":2.1}),
            json!({"thinking":"admin"}),
            json!({"reasoning":"other"}),
        ] {
            assert!(describe("qwen3.5-2b", &bad, false).is_err())
        }
        let id = "qwen4-35b-a3b";
        assert_eq!(
            describe(id, &json!({"reasoning":"deep"}), true),
            describe(id, &json!({"reasoning":"fast"}), false)
        );
        assert!(describe("bge-m3", &json!({}), false).is_err());
        assert!(describe("../elsewhere", &json!({}), false).is_err());
    }
}
