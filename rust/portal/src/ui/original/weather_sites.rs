//! Original WebView handlers for site and provider operations:
//! - `objects.documents`
//! - `update.sites.preview` / `update.sites.page` / `update.sites.apply`
//! - `terrain.tours.route` / `terrain.tours.weather`
//!
//! Never fabricates external routing, weather forecasts, or authenticated GLPI downloads.
use super::*;
pub(super) use records_cache::terrain_book::patches::{State, access};

pub(super) const OPS: &[&str] = &[
    "objects.documents",
    "update.sites.preview",
    "update.sites.page",
    "update.sites.apply",
    "terrain.tours.route",
    "terrain.tours.weather",
];

const ERR_OBJECTS_LIVE: &str =
    "Le téléchargement des pièces jointes exige une session GLPI authentifiée hors simulation.";
const ERR_PROVIDER_CONSENT: &str =
    "Confirmez l’envoi des coordonnées de la tournée au fournisseur externe configuré.";
const ERR_PROVIDER_COORDS: &str = "Coordonnées de tournée invalides (1 à 50 étapes).";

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
    pub(super) fn weather_sites_action(&mut self, op: &str, a: &Value) -> Local<Value> {
        let role = self.profile.active();
        if role == Role::User || policy::blocked() {
            return Err(PROFILE);
        }

        match op {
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
