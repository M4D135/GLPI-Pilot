use super::*;
mod display;
mod navigation;
use crate::{team, workspace};
use display::integer;
use std::path::PathBuf;
const INVALID: &str = "Préférences d’affichage invalides.";
const STALE: &str =
    "La présentation a changé. Rouvrez l’application avant de modifier les préférences.";

fn zoom(n: i64) -> i64 {
    (n.clamp(75, 150) + 2) / 5 * 5
}
pub(super) fn defaults() -> Value {
    let mut reference: Value =
        serde_json::from_str(include_str!("../../../../parity/original.json"))
            .expect("pinned settings");
    reference["defaults"].take()
}
fn preference(key: &str, value: &Value) -> bool {
    let route = |s: &str| {
        !s.is_empty() && s.len() <= 64 && s.bytes().all(|b| b.is_ascii_lowercase() || b == b'-')
    };
    match key {
        "accent" => matches!(
            value.as_str(),
            Some("blue" | "violet" | "green" | "orange" | "rose")
        ),
        "density" => matches!(value.as_str(), Some("compact" | "balanced" | "comfortable")),
        "colorVision" => matches!(
            value.as_str(),
            Some("standard" | "deuteranopia" | "protanopia" | "tritanopia")
        ),
        "followWindowsTheme"
        | "followWindowsMotion"
        | "contrastTheme"
        | "highContrast"
        | "reduceMotion"
        | "focusMode"
        | "navigationCollapsed"
        | "onboardingCompleted" => value.is_boolean(),
        "navigationGroups" => value.as_object().is_some_and(|o| {
            o.len() <= 80
                && o.iter()
                    .all(|(k, v)| route(k) && v.as_str().is_some_and(route))
        }),
        "frozenColumns" => value.as_u64().is_some_and(|n| n <= 8),
        "navigationOrder" | "hiddenNavigation" | "pinnedNavigation" | "navigationGroupOrder" => {
            value.as_array().is_some_and(|a| {
                a.len() <= 80
                    && a.iter().all(|v| {
                        v.as_str().is_some_and(|s| {
                            route(s)
                                && !(key == "hiddenNavigation" && matches!(s, "home" | "settings"))
                        })
                    })
            })
        }
        _ => false,
    }
}
pub(super) fn apply(target: &mut Value, args: &Value) -> Local<()> {
    let mut theme = target["theme"].clone();
    let mut size = target["interfaceZoomPercent"].clone();
    let mut prefs = target["interface"].clone();
    if let Some(t) = args.get("theme") {
        if !matches!(t.as_str(), Some("light" | "dark")) {
            return Err(INVALID);
        }
        theme = t.clone();
        if args.get("preferences").is_none() {
            prefs["followWindowsTheme"] = json!(false);
            prefs["contrastTheme"] = json!(false)
        }
    }
    if let Some(n) = args.get("zoom") {
        size = json!(zoom(n.as_i64().ok_or(INVALID)?));
    }
    if let Some(map) = args.get("preferences") {
        for (k, v) in map.as_object().ok_or(INVALID)? {
            if prefs.get(k) == Some(v) {
                continue;
            }
            if !preference(k, v) {
                return Err(INVALID);
            }
            prefs[k] = v.clone();
        }
    }
    target["theme"] = theme;
    target["interfaceZoomPercent"] = size;
    target["interface"] = prefs;
    Ok(())
}
pub(super) struct Settings {
    pub value: Value,
    pub desktop: Value,
    theme_chosen: bool,
    path: PathBuf,
    source: Option<Vec<u8>>,
}
impl Settings {
    fn read(path: &std::path::Path) -> Local<Option<Vec<u8>>> {
        path.try_exists()
            .map_err(|_| team::IO)?
            .then(|| team::read(path, 131072))
            .transpose()
    }
    pub fn load(check: bool) -> Local<Self> {
        let base = work::local(check)?;
        let path = base.join("apparence-v1.bin");
        let source = Self::read(&path)?;
        let mut value = defaults();
        let mut desktop = Value::Null;
        if let Some(raw) = &source {
            // Read only the local appearance projection. No preference file
            // can grant permission to invoke the command or change a role.
            let prefs: Value = workspace::unseal(raw)?;
            desktop = prefs["desktop"].clone();
            value = display::project(&value, &prefs, true)?;
        }
        Ok(Self {
            desktop,
            value,
            path,
            theme_chosen: source.is_some(),
            source,
        })
    }
    pub(super) fn appearance(&mut self, args: &Value, role: Role, demo: bool) -> Local<()> {
        let next = display::update(&self.value, args, role, self.theme_chosen)?;
        if demo {
            self.value = next;
        } else {
            self.persist(next, role)?;
            self.theme_chosen |= args.get("theme").is_some();
        }
        Ok(())
    }
    pub fn change(&mut self, change: &Value, role: Role) -> Local<()> {
        if role == Role::User || policy::blocked() {
            return Err(PROFILE);
        }
        let mut value = self.value.clone();
        apply(&mut value, change)?;
        self.persist(value, role)?;
        self.theme_chosen |= change.get("theme").is_some();
        Ok(())
    }
    pub(super) fn save_desktop(&mut self, desktop: Value, role: Role) -> Local<()> {
        if self.desktop == desktop {
            return Ok(());
        }
        let previous = std::mem::replace(&mut self.desktop, desktop);
        if let Err(e) = self.persist(self.value.clone(), role) {
            self.desktop = previous;
            return Err(e);
        }
        Ok(())
    }
    fn persist(&mut self, value: Value, role: Role) -> Local<()> {
        if role == Role::User || policy::blocked() {
            return Err(PROFILE);
        }
        let saved = workspace::sealed(
            &json!({"theme":value["theme"],"zoom":value["interfaceZoomPercent"],"preferences":value["interface"],"desktop":self.desktop}),
        )?;
        let base = self.path.parent().ok_or(team::IO)?;
        std::fs::create_dir_all(base).map_err(|_| team::IO)?;
        team::write_checked(&self.path, &saved, self.source.is_some(), || {
            if policy::blocked()
                || policy::profile().active() != role
                || Self::read(&self.path)? != self.source
            {
                Err(STALE)
            } else {
                Ok(())
            }
        })?;
        self.source = Some(saved);
        self.value = value;
        Ok(())
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn original_defaults_and_zoom_match_631() {
        let expected: Value =
            serde_json::from_str(include_str!("../../../../parity/original.json")).unwrap();
        let mut s = defaults();
        assert_eq!(s["interface"]["followWindowsTheme"], true);
        assert_eq!(s["interfaceZoomPercent"], 100);
        assert_eq!(s["exportFolder"], "");
        for row in expected["zoom"].as_array().unwrap() {
            apply(&mut s, &json!({"zoom":row["input"]})).unwrap();
            assert_eq!(s["interfaceZoomPercent"], row["output"]);
        }
    }
    #[test]
    fn original_theme_and_navigation_keep_settings_intact() {
        let mut s = defaults();
        apply(&mut s, &json!({"theme":"light"})).unwrap();
        assert_eq!(s["interface"]["followWindowsTheme"], false);
        apply(
            &mut s,
            &json!({"preferences":{"contrastTheme":true,"navigationCollapsed":true}}),
        )
        .unwrap();
        let before = s.clone();
        for change in [
            json!({"theme":"pink"}),
            json!({"preferences":{"hiddenNavigation":["settings"]}}),
            json!({"preferences":{"portalUrl":"bad"},"zoom":130}),
            json!({"zoom":"90"}),
        ] {
            assert!(apply(&mut s, &change).is_err());
            assert_eq!(s, before)
        }
    }
}
