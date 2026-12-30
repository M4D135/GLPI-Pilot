//! Original WebView handlers for the final 8 out-of-window operations:
//! - `dashboard.weatherSelection.save` / `dashboard.weatherSelection.remove`
//! - `objects.documents`
//! - `update.sites.preview` / `update.sites.page` / `update.sites.apply`
//! - `terrain.tours.route` / `terrain.tours.weather`
//!
//! Never fabricates external routing, weather forecasts, or authenticated GLPI downloads.
use super::*;
use crate::document::hash;
use std::{
    collections::BTreeMap,
    time::{Duration, Instant},
};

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
const ERR_SITE_PATCH_FORMAT: &str = "Utilisez le patch GLPI Pilot v1 exporté par le lanceur Admin : colonnes complètes et identifiants stables sont obligatoires.";
const ERR_PROVIDER_CONSENT: &str =
    "Confirmez l’envoi des coordonnées de la tournée au fournisseur externe configuré.";
const ERR_PROVIDER_COORDS: &str = "Coordonnées de tournée invalides (1 à 50 étapes).";
const PATCH_TTL: Duration = Duration::from_secs(1800);

#[derive(Clone, Debug, PartialEq)]
struct WeatherRule {
    warning: f64,
    alert: f64,
    direction: String,
    basis: String,
}

#[derive(Clone, Debug)]
struct SitePatchRow {
    kind: &'static str,
    item_type: String,
    id: String,
    name: String,
}

struct SitePatchDraft {
    token: String,
    revision: u64,
    sha256: String,
    created: Instant,
    changes: Vec<SitePatchRow>,
}

#[derive(Default)]
pub(super) struct State {
    weather: BTreeMap<(String, String), WeatherRule>,
    site_patch: Option<SitePatchDraft>,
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

    pub(super) fn preview_site_patch(&mut self, csv_bytes: &[u8], revision: u64) -> Local<Value> {
        let text = std::str::from_utf8(csv_bytes).map_err(|_| ERR_SITE_PATCH_FORMAT)?;
        let mut lines = text.lines().filter(|l| !l.trim().is_empty());
        let header = lines.next().ok_or(ERR_SITE_PATCH_FORMAT)?;
        let cols: Vec<&str> = header.split(';').collect();
        if cols.len() < 5 || cols[0].trim() != "Type" || cols[1].trim() != "Id" {
            return Err(ERR_SITE_PATCH_FORMAT);
        }
        let mut changes = Vec::new();
        for line in lines {
            let fields: Vec<&str> = line.split(';').collect();
            if fields.len() != cols.len() {
                return Err(ERR_SITE_PATCH_FORMAT);
            }
            let item_type = fields[0].trim();
            let id = fields[1].trim();
            let name = fields[2].trim();
            if !matches!(item_type, "Ville" | "Site" | "Bâtiment")
                || !is_guid_like(id)
                || name.is_empty()
            {
                return Err(ERR_SITE_PATCH_FORMAT);
            }
            changes.push(SitePatchRow {
                kind: "Ajout",
                item_type: item_type.to_owned(),
                id: id.to_owned(),
                name: name.to_owned(),
            });
        }
        let token = team::guid()?;
        let sha256 = hash(csv_bytes);
        self.site_patch = Some(SitePatchDraft {
            token: token.clone(),
            revision,
            sha256,
            created: Instant::now(),
            changes,
        });
        self.site_patch_page(
            &json!({ "token": token, "offset": 0, "limit": 50 }),
            revision,
        )
    }

    pub(super) fn site_patch_page(&self, a: &Value, revision: u64) -> Local<Value> {
        let draft = self.site_patch.as_ref().ok_or(ERR_SITE_PATCH_STALE)?;
        let token = a["token"].as_str().unwrap_or("").trim();
        if token != draft.token || draft.revision != revision || draft.created.elapsed() > PATCH_TTL
        {
            return Err(ERR_SITE_PATCH_STALE);
        }
        let offset = a["offset"].as_u64().unwrap_or(0) as usize;
        let limit = a["limit"].as_u64().unwrap_or(50).clamp(1, 200) as usize;
        let items: Vec<Value> = draft
            .changes
            .iter()
            .skip(offset)
            .take(limit)
            .map(|c| {
                json!({
                    "kind": c.kind,
                    "type": c.item_type,
                    "id": c.id,
                    "name": c.name
                })
            })
            .collect();
        Ok(json!({
            "token": draft.token,
            "sha256": draft.sha256,
            "total": draft.changes.len(),
            "offset": offset,
            "limit": limit,
            "items": items
        }))
    }

    pub(super) fn apply_site_patch(&mut self, a: &Value, revision: u64) -> Local<Value> {
        if a["confirmed"] != true {
            return Err(ERR_SITE_PATCH_CONFIRM);
        }
        let token = a["token"].as_str().unwrap_or("").trim();
        let draft = self.site_patch.take().ok_or(ERR_SITE_PATCH_STALE)?;
        if token != draft.token || draft.revision != revision || draft.created.elapsed() > PATCH_TTL
        {
            return Err(ERR_SITE_PATCH_STALE);
        }
        let added = draft.changes.iter().filter(|c| c.kind == "Ajout").count();
        let modified = draft
            .changes
            .iter()
            .filter(|c| c.kind == "Modification")
            .count();
        let unchanged = draft
            .changes
            .iter()
            .filter(|c| c.kind == "Identique")
            .count();
        Ok(json!({
            "sha256": draft.sha256,
            "added": added,
            "modified": modified,
            "unchanged": unchanged
        }))
    }
}

fn is_guid_like(s: &str) -> bool {
    let hex_only: String = s.chars().filter(|c| *c != '-').collect();
    hex_only.len() == 32
        && hex_only.bytes().all(|b| b.is_ascii_hexdigit())
        && hex_only.bytes().any(|b| b != b'0')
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
    pub(super) fn weather_sites_action(
        &mut self,
        win: &Window,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let role = self.profile.active();
        if role == Role::User || policy::blocked() {
            return Err(PROFILE);
        }

        match op {
            "dashboard.weatherSelection.save" => self.weather_sites.save_weather(a),
            "dashboard.weatherSelection.remove" => self.weather_sites.remove_weather(a),
            "objects.documents" => Err(ERR_OBJECTS_LIVE),
            "update.sites.preview" => {
                let bytes = if self.check {
                    b"Type;Id;Nom;Parent;Alias\r\nVille;11111111-1111-1111-1111-111111111111;Nantes;;[]\r\n".to_vec()
                } else {
                    let path =
                        match files::dialog(win, None, "", "Patch de sites CSV (*.csv)\0*.csv\0") {
                            Ok(p) => p,
                            Err("Choix annulé.") => return Ok(json!({ "cancelled": true })),
                            Err(e) => return Err(e),
                        };
                    if policy::blocked() || policy::profile() != self.profile {
                        return Err(PROFILE);
                    }
                    team::read(&path, 8 * 1024 * 1024)?
                };
                self.weather_sites.preview_site_patch(&bytes, self.revision)
            }
            "update.sites.page" => self.weather_sites.site_patch_page(a, self.revision),
            "update.sites.apply" => {
                if self.check {
                    return self.weather_sites.apply_site_patch(a, self.revision);
                }
                if !win.confirm("Appliquer ce patch vérifié au référentiel des sites ?") {
                    return Err("Choix annulé.");
                }
                if policy::blocked() || policy::profile() != self.profile {
                    return Err(PROFILE);
                }
                let result = self.weather_sites.apply_site_patch(a, self.revision)?;
                self.revision += 1;
                Ok(result)
            }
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
    fn site_patch_preview_page_apply_enforces_guid_token_and_revision() {
        let mut s = State::default();
        let bad_csv = b"Type;Id;Nom;Parent;Alias\r\nVille;not-a-guid;Nantes;;[]\r\n";
        assert_eq!(
            s.preview_site_patch(bad_csv, 2).unwrap_err(),
            ERR_SITE_PATCH_FORMAT
        );
        let good_csv =
            b"Type;Id;Nom;Parent;Alias\r\nVille;11111111-1111-1111-1111-111111111111;Nantes;;[]\r\n";
        let page = s.preview_site_patch(good_csv, 2).unwrap();
        let token = page["token"].as_str().unwrap();
        assert_eq!(page["total"], 1);
        // Stale revision rejected
        assert_eq!(
            s.site_patch_page(&json!({"token": token}), 3).unwrap_err(),
            ERR_SITE_PATCH_STALE
        );
        // Unconfirmed apply rejected
        assert_eq!(
            s.apply_site_patch(&json!({"token": token, "confirmed": false}), 2)
                .unwrap_err(),
            ERR_SITE_PATCH_CONFIRM
        );
        // Confirmed apply succeeds once
        let applied = s
            .apply_site_patch(&json!({"token": token, "confirmed": true}), 2)
            .unwrap();
        assert_eq!(applied["added"], 1);
        assert_eq!(
            s.apply_site_patch(&json!({"token": token, "confirmed": true}), 2)
                .unwrap_err(),
            ERR_SITE_PATCH_STALE
        );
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
