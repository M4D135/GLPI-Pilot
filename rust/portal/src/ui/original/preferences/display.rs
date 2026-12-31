//! The appearance command replaces the typed preference object. Distribution
//! files instead use the strict, partial merge in the parent module.
use super::*;

pub(super) fn integer(v: &Value, key: &str, default: i32) -> Local<i32> {
    v.get(key).map_or(Ok(default), |n| {
        n.as_i64()
            .and_then(|i| i32::try_from(i).ok())
            .ok_or(INVALID)
    })
}
fn appearance(input: &Value, explicit: bool) -> Local<Value> {
    let obj = input.as_object().ok_or(INVALID)?;
    // The pinned defaults contain every serializable property except false contrast.
    let mut out = defaults()["interface"].take();
    let contrast = match obj.get("contrastTheme") {
        None => false,
        Some(v) => v.as_bool().ok_or(INVALID)?,
    };
    if contrast {
        out["contrastTheme"] = json!(true);
    }
    out["followWindowsTheme"] = json!(!explicit && !contrast);
    for (name, value) in obj {
        match name.as_str() {
            "accent" | "density" | "colorVision" => {
                if !value.is_null() && !value.is_string() {
                    return Err(INVALID);
                }
                if preference(name, value) {
                    out[name] = value.clone()
                }
            }
            "preferredMonitor" => {
                if !value.is_null() {
                    let monitor = value
                        .as_str()
                        .filter(|s| s.encode_utf16().count() <= 1024 && !s.contains('\0'))
                        .ok_or(INVALID)?;
                    out[name] = json!(monitor);
                }
            }
            "windowLeft" | "windowTop" if value.is_null() => (),
            "windowWidth" | "windowHeight" | "windowLeft" | "windowTop" => {
                let n = value.as_f64().filter(|n| n.is_finite()).ok_or(INVALID)?;
                if n >= 0.0 || matches!(name.as_str(), "windowLeft" | "windowTop") {
                    out[name] = value.clone();
                }
            }
            "windowPixelBounds" if !value.is_null() => {
                let rect = value.as_array().ok_or(INVALID)?;
                if !rect.iter().all(|n| n.as_f64().is_some_and(f64::is_finite)) {
                    return Err(INVALID);
                }
                if let [_, _, width, height] = rect.as_slice()
                    && width.as_f64().is_some_and(|n| n > 0.0)
                    && height.as_f64().is_some_and(|n| n > 0.0)
                {
                    out[name] = value.clone()
                }
            }
            k if out[k].is_boolean() => out[k] = json!(value.as_bool().ok_or(INVALID)?),
            // Unknown JSON cannot introduce another setting into this projection.
            _ => (),
        }
    }
    out["frozenColumns"] = json!(integer(input, "frozenColumns", 2)?.clamp(0, 8));
    navigation::set(input, &mut out)?;
    Ok(out)
}

pub(super) fn update(current: &Value, args: &Value, role: Role, chosen: bool) -> Local<Value> {
    launch::access(role, "app.appearance")?;
    project(current, args, chosen)
}
pub(super) fn project(current: &Value, args: &Value, chosen: bool) -> Local<Value> {
    if !args.is_object() {
        return Err(INVALID);
    }
    let mut next = current.clone();
    if let Some(t) = args.get("theme") {
        let theme = t
            .as_str()
            .filter(|s| s.encode_utf16().count() <= 10 && !s.chars().any(char::is_control))
            .ok_or("Champ texte invalide : theme")?;
        next["theme"] = json!(theme);
        if args.get("preferences").is_none() {
            next["interface"]["followWindowsTheme"] = json!(false);
            next["interface"]
                .as_object_mut()
                .ok_or(INVALID)?
                .remove("contrastTheme");
        }
    }
    if let Some(n) = args.get("zoom") {
        let i = n
            .as_i64()
            .filter(|i| (75..=150).contains(i))
            .ok_or("Valeur numérique hors limites : zoom")?;
        next["interfaceZoomPercent"] = json!(zoom(i));
    }
    if let Some(input) = args.get("preferences") {
        next["interface"] = appearance(
            input,
            (chosen || args.get("theme").is_some())
                && matches!(next["theme"].as_str(), Some("dark" | "light")),
        )?;
    }
    Ok(next)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn displaydesk_appearance_routes_profiles_errors_and_reopen() {
        let oracle: Value = serde_json::from_str(include_str!(
            "../../../../../parity/displaydesk-session.json"
        ))
        .unwrap();
        let mut current = oracle["initial"].clone();
        let mut chosen = false;
        let calls = oracle["calls"].as_array().unwrap();
        assert_eq!(calls.len(), 47);
        for (i, c) in calls.iter().enumerate() {
            assert_eq!(current, c["before"], "before {i}");
            let role = match c["role"].as_str().unwrap() {
                "admin" => Role::Admin,
                "tech" => Role::Tech,
                "user" => Role::User,
                _ => panic!(),
            };
            assert_eq!(c["name"], "app.appearance");
            match update(&current, &c["input"], role, chosen) {
                Err(e) => {
                    assert_ne!(c["error"], "", "unexpected refusal {i}: {e}");
                    assert!(c["result"].is_null());
                    if role == Role::User
                        || c["error"].as_str().unwrap().starts_with("Champ texte")
                        || c["input"]["zoom"].is_number()
                    {
                        assert_eq!(c["error"], e, "error {i}");
                    }
                }
                Ok(next) => {
                    assert_eq!(c["error"], "", "unexpected success {i}");
                    assert_eq!(c["result"], next, "result {i}");
                    chosen |= c["input"].get("theme").is_some();
                    current = next;
                    let file = json!({"theme":current["theme"],"zoom":current["interfaceZoomPercent"],"preferences":current["interface"]});
                    let restored = project(&oracle["initial"], &file, true).unwrap();
                    assert_eq!(restored, current, "reopen {i}");
                }
            }
            assert_eq!(current, c["after"], "after {i}");
        }
    }
}
