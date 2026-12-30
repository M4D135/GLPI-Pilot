//! Original WebView handlers for the final 8 out-of-window operations:
//! - `dashboard.weatherSelection.save` / `dashboard.weatherSelection.remove`
//! - `objects.documents`
//! - `update.sites.preview` / `update.sites.page` / `update.sites.apply`
//! - `terrain.tours.route` / `terrain.tours.weather`
//!
//! Never fabricates external routing, weather forecasts, or authenticated GLPI downloads.
use super::*;
use crate::atlas::draft::patch::portal;
use std::collections::BTreeMap;

pub(super) const OPS: &[&str] = &[
    "dashboard.weatherSelection.save",
    "dashboard.weatherSelection.remove",
    "objects.documents",
    "update.sites.preview",
    "update.sites.page",
    "update.sites.apply",
    "terrain.tours.route",
    "terrain.tours.weather",
];

const ERR_WEATHER_WIDGET: &str = "Choisissez un widget météo applicable au périmètre courant.";
const ERR_WEATHER_THRESHOLDS: &str =
    "Indiquez deux seuils distincts positifs, un sens (high/low) et une base valide.";
const ERR_WEATHER_CONFIRM: &str = "Confirmez le retrait des seuils météo pour cette sélection.";
const ERR_OBJECTS_LIVE: &str =
    "Le téléchargement des pièces jointes exige une session GLPI authentifiée hors simulation.";
const ERR_SITE_PATCH_STALE: &str =
    "L’aperçu du patch des sites a expiré ou la session a changé. Rechargez l’aperçu.";
const ERR_SITE_PATCH_CONFIRM: &str =
    "Confirmez les valeurs du comparatif avant d’appliquer le patch.";
const ERR_PROVIDER_CONSENT: &str =
    "Confirmez l’envoi des coordonnées de la tournée au fournisseur externe configuré.";
const ERR_PROVIDER_COORDS: &str = "Coordonnées de tournée invalides (1 à 50 étapes).";

#[derive(Clone, Debug, PartialEq)]
struct WeatherRule {
    warning: f64,
    alert: f64,
    direction: String,
    basis: String,
}

#[derive(Default)]
pub(super) struct State {
    weather: BTreeMap<(String, String), WeatherRule>,
    site_patch: Option<portal::Review>,
}

impl State {
    pub(super) fn save_weather(&mut self, a: &Value) -> Local<Value> {
        let widget_id = a["widgetId"]
            .as_str()
            .map(str::trim)
            .filter(|s| !s.is_empty() && s.len() <= 96)
            .ok_or(ERR_WEATHER_WIDGET)?;
        let selection_key = a["selectionKey"]
            .as_str()
            .map(str::trim)
            .filter(|s| !s.is_empty() && s.len() <= 200)
            .ok_or(ERR_WEATHER_WIDGET)?;
        let warning = a["warning"]
            .as_f64()
            .filter(|v| v.is_finite() && *v >= 0.0)
            .ok_or(ERR_WEATHER_THRESHOLDS)?;
        let alert = a["alert"]
            .as_f64()
            .filter(|v| v.is_finite() && *v >= 0.0)
            .ok_or(ERR_WEATHER_THRESHOLDS)?;
        if (warning - alert).abs() < f64::EPSILON {
            return Err(ERR_WEATHER_THRESHOLDS);
        }
        let direction = a["direction"].as_str().unwrap_or("high");
        if !matches!(direction, "high" | "low") {
            return Err(ERR_WEATHER_THRESHOLDS);
        }
        let basis = a["basis"].as_str().unwrap_or("count");
        if !matches!(basis, "count" | "total" | "open" | "resolved" | "assigned") {
            return Err(ERR_WEATHER_THRESHOLDS);
        }
        if basis != "count" && (warning > 100.0 || alert > 100.0) {
            return Err(ERR_WEATHER_THRESHOLDS);
        }
        let rule = WeatherRule {
            warning,
            alert,
            direction: direction.to_owned(),
            basis: basis.to_owned(),
        };
        self.weather
            .insert((widget_id.to_owned(), selection_key.to_owned()), rule);
        Ok(json!({
            "saved": true,
            "widgetId": widget_id,
            "selectionKey": selection_key,
            "warning": warning,
            "alert": alert,
            "direction": direction,
            "basis": basis
        }))
    }

    pub(super) fn remove_weather(&mut self, a: &Value) -> Local<Value> {
        if a["confirmed"] != true {
            return Err(ERR_WEATHER_CONFIRM);
        }
        let widget_id = a["widgetId"]
            .as_str()
            .map(str::trim)
            .filter(|s| !s.is_empty() && s.len() <= 96)
            .ok_or(ERR_WEATHER_WIDGET)?;
        let selection_key = a["selectionKey"]
            .as_str()
            .map(str::trim)
            .filter(|s| !s.is_empty() && s.len() <= 200)
            .ok_or(ERR_WEATHER_WIDGET)?;
        let removed = self
            .weather
            .remove(&(widget_id.to_owned(), selection_key.to_owned()))
            .is_some();
        Ok(json!({
            "removed": removed,
            "widgetId": widget_id,
            "selectionKey": selection_key
        }))
    }
}

pub(super) fn validate_provider_request(a: &Value) -> Local<usize> {
    if a["confirmed"] != true {
        return Err(ERR_PROVIDER_CONSENT);
    }
    let stops = a["stops"]
        .as_array()
        .filter(|arr| !arr.is_empty() && arr.len() <= 50)
        .ok_or(ERR_PROVIDER_COORDS)?;
    for stop in stops {
        let lat = stop["lat"].as_f64().ok_or(ERR_PROVIDER_COORDS)?;
        let lon = stop["lon"].as_f64().ok_or(ERR_PROVIDER_COORDS)?;
        if !lat.is_finite()
            || !lon.is_finite()
            || !(-90.0..=90.0).contains(&lat)
            || !(-180.0..=180.0).contains(&lon)
        {
            return Err(ERR_PROVIDER_COORDS);
        }
    }
    Ok(stops.len())
}

impl Host {
    pub(super) fn site_patch_action(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        use crate::{site::Site, workspace::Store};
        let profile = self.profile;
        let role = profile.active();
        if self.check
            || self.demo.is_some()
            || self.records_cache.file.is_some()
            || self.archives.busy()
            || role != Role::Admin
        {
            return Err(PROFILE);
        }
        let epoch = policy::generation();
        let context = (epoch, self.revision);
        let valid = || {
            if policy::blocked()
                || policy::generation() != epoch
                || policy::profile() != profile
                || web.local_source().is_none()
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        valid()?;
        let root = Site::parse(&archives::site(&self.settings.value)?).ok_or(PROFILE)?;
        let base = work::local(false)?;
        let open = || Store::open(&base, root.home(), role);
        if op == "admin.sites.export" {
            let mut picked = None;
            if !web.confirming(id, || {
                picked = Some(super::super::folders::pick(win, false, 33));
                true
            }) {
                return Ok(json!({"cancelled":true}));
            }
            valid()?;
            let folder = match picked.ok_or(PROFILE)? {
                Ok(folder) => folder,
                Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                Err(e) => return Err(e),
            };
            if !web.confirming(id,||win.confirm(&format!("Exporter les sites enregistrés avec leurs contacts dans un nouveau sous-dossier de {} ?",folder.display()))){
                return Ok(json!({"cancelled":true}));
            }
            valid()?;
            let store = open()?;
            valid()?;
            return portal::export(&store, role, &folder);
        }
        if op == "update.sites.preview" {
            self.weather_sites.site_patch = None;
            let review = portal::Review::open(&open()?, role, context)?;
            let page = review.page(&Value::Null)?;
            valid()?;
            self.weather_sites.site_patch = Some(review);
            return Ok(page);
        }
        let review = self
            .weather_sites
            .site_patch
            .as_ref()
            .ok_or(ERR_SITE_PATCH_STALE)?;
        review.validate(&open()?, role, context, a)?;
        if op == "update.sites.page" {
            let page = review.page(a)?;
            valid()?;
            return Ok(page);
        }
        if op != "update.sites.apply" || a["confirmed"] != true {
            return Err(ERR_SITE_PATCH_CONFIRM);
        }
        if !web.confirming(id, || {
            win.confirm(
                "Appliquer les modifications comparées après sauvegarde du référentiel local ?",
            )
        }) {
            return Err("Choix annulé.");
        }
        valid()?;
        let review = self
            .weather_sites
            .site_patch
            .take()
            .ok_or(ERR_SITE_PATCH_STALE)?;
        let result = review.apply(&mut open()?, role, context, a, valid)?;
        if result["backupPath"] != "" {
            self.revision += 1;
        }
        Ok(result)
    }
    pub(super) fn weather_sites_action(&mut self, op: &str, a: &Value) -> Local<Value> {
        let role = self.profile.active();
        if role == Role::User || policy::blocked() {
            return Err(PROFILE);
        }

        match op {
            "dashboard.weatherSelection.save" => self.weather_sites.save_weather(a),
            "dashboard.weatherSelection.remove" => self.weather_sites.remove_weather(a),
            "objects.documents" => Err(ERR_OBJECTS_LIVE),
            "terrain.tours.route" | "terrain.tours.weather" => {
                let count = validate_provider_request(a)?;
                Ok(json!({
                    "available": false,
                    "offline": true,
                    "stops": count,
                    "kind": if op == "terrain.tours.route" { "route" } else { "weather" },
                    "message": "Service externe d’itinéraire ou de météo désactivé hors ligne. Aucune donnée distante n’a été simulée."
                }))
            }
            _ => Err(UNAVAILABLE),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn weather_selection_enforces_distinct_thresholds_and_confirmed_removal() {
        let mut s = State::default();
        // Equal thresholds rejected
        assert_eq!(
            s.save_weather(&json!({
                "widgetId": "w1",
                "selectionKey": "site:nord",
                "warning": 10.0,
                "alert": 10.0,
                "direction": "high",
                "basis": "count"
            }))
            .unwrap_err(),
            ERR_WEATHER_THRESHOLDS
        );
        // Percentage > 100 rejected
        assert_eq!(
            s.save_weather(&json!({
                "widgetId": "w1",
                "selectionKey": "site:nord",
                "warning": 50.0,
                "alert": 120.0,
                "direction": "high",
                "basis": "open"
            }))
            .unwrap_err(),
            ERR_WEATHER_THRESHOLDS
        );
        // Valid save + confirmed removal
        let saved = s
            .save_weather(&json!({
                "widgetId": "w1",
                "selectionKey": "site:nord",
                "warning": 5.0,
                "alert": 15.0,
                "direction": "high",
                "basis": "count"
            }))
            .unwrap();
        assert_eq!(saved["saved"], true);
        assert_eq!(
            s.remove_weather(&json!({"widgetId": "w1", "selectionKey": "site:nord"}))
                .unwrap_err(),
            ERR_WEATHER_CONFIRM
        );
        let removed = s
            .remove_weather(&json!({
                "widgetId": "w1",
                "selectionKey": "site:nord",
                "confirmed": true
            }))
            .unwrap();
        assert_eq!(removed["removed"], true);
    }

    #[test]
    fn tour_providers_require_consent_and_valid_coordinates() {
        assert_eq!(
            validate_provider_request(
                &json!({"confirmed": false, "stops": [{"lat": 47.2, "lon": -1.5}]})
            )
            .unwrap_err(),
            ERR_PROVIDER_CONSENT
        );
        assert_eq!(
            validate_provider_request(
                &json!({"confirmed": true, "stops": [{"lat": 95.0, "lon": 0.0}]})
            )
            .unwrap_err(),
            ERR_PROVIDER_COORDS
        );
        assert_eq!(
            validate_provider_request(
                &json!({"confirmed": true, "stops": [{"lat": 47.218, "lon": -1.553}]})
            )
            .unwrap(),
            1
        );
    }
}
