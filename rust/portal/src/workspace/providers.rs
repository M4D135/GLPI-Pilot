//! Opt-in routing and weather for the ordered local tour. Never give the
//! transport a ticket, site label, note, session, date other than the visit or
//! arbitrary response text for display.
use super::{Store, require, sealed, unseal};
use crate::{
    atlas::Place,
    team::{self, Result},
};
use glpi_pilot::permissions::Role;
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::{
    collections::BTreeMap,
    time::{Duration, Instant},
};
use url::Url;

const ADDRESS: &str = "L’adresse du fournisseur doit être HTTP(S), sans identifiant, paramètre ni fragment. Utiliser un service autorisé.";
const PROFILE: &str = "Profil routier invalide.";
const BAD: &str = "Réglages de fournisseurs terrain invalides.";
const DENIED: &str = "Autorisez explicitement l’envoi des coordonnées avant le calcul routier.";
const REFUSED: &str =
    "Le fournisseur n’a pas répondu en JSON, a refusé la demande ou a redirigé la requête.";
const LIMIT: usize = 2 * 1024 * 1024;
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "PascalCase", deny_unknown_fields, default)]
pub struct Settings {
    routing_endpoint: String,
    routing_profile: String,
    weather_endpoint: String,
}
impl Default for Settings {
    fn default() -> Self {
        Self {
            routing_endpoint: String::new(),
            routing_profile: "driving".into(),
            weather_endpoint: String::new(),
        }
    }
}
pub(crate) fn endpoint(raw: &str) -> Result<Url> {
    if raw.encode_utf16().count() > 1000
        || raw.contains(['\\', '@', '?', '#'])
        || raw.chars().any(char::is_control)
    {
        return Err(ADDRESS);
    }
    let url = Url::parse(raw.trim()).map_err(|_| ADDRESS)?;
    if !matches!(url.scheme(), "http" | "https")
        || !url.has_host()
        || url.port_or_known_default().unwrap_or_default() == 0
        || !url.username().is_empty()
        || url.password().is_some()
        || url.path().starts_with("//")
        || url.fragment().is_some()
        || url.query().is_some()
    {
        return Err(ADDRESS);
    }
    Ok(url)
}
impl Settings {
    pub fn parse(raw: &str) -> Result<Self> {
        if raw.encode_utf16().count() > 5000 {
            return Err(BAD);
        }
        let s: Self = serde_json::from_str(raw).map_err(|_| BAD)?;
        s.validate()?;
        Ok(s)
    }
    pub(crate) fn original(input: &Value) -> Result<Self> {
        if !input.is_object() || input.to_string().encode_utf16().count() > 5000 {
            return Err("Données absentes ou trop volumineuses : settings");
        }
        let mut v = Self::default();
        for (k, slot) in [
            ("routingEndpoint", &mut v.routing_endpoint),
            ("routingProfile", &mut v.routing_profile),
            ("weatherEndpoint", &mut v.weather_endpoint),
        ] {
            if let Some(value) = input.get(k) {
                *slot = value.as_str().ok_or(BAD)?.to_owned();
            }
        }
        v.validate()?;
        Ok(v)
    }
    pub(crate) fn view(&self) -> Value {
        serde_json::json!({"routingEndpoint":self.routing_endpoint,"routingProfile":self.routing_profile,"weatherEndpoint":self.weather_endpoint})
    }
    pub fn show(&self) -> Result<String> {
        serde_json::to_string(self).map_err(|_| BAD)
    }
    fn validate(&self) -> Result<()> {
        for s in [&self.routing_endpoint, &self.weather_endpoint] {
            if !s.is_empty() {
                endpoint(s)?;
            }
        }
        let profile = &self.routing_profile;
        if !(1..=40).contains(&profile.len())
            || !profile
                .bytes()
                .all(|c| c.is_ascii_alphanumeric() || matches!(c, b'-' | b'_'))
        {
            return Err(PROFILE);
        }
        Ok(())
    }
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Saved {
    site: String,
    settings: Settings,
}
impl Store {
    pub fn providers(&self, role: Role) -> Result<Settings> {
        require(role, false)?;
        let p = self.root.join("terrain-services.v1");
        if !p.try_exists().map_err(|_| team::IO)? {
            return Ok(Settings::default());
        }
        let saved: Saved = unseal(&team::read(&p, 16384)?)?;
        if saved.site != self.scope() {
            return Err(BAD);
        }
        saved.settings.validate()?;
        Ok(saved.settings)
    }
    pub fn save_providers(&self, role: Role, old: &Settings, new: &Settings) -> Result<()> {
        self.save_checked_providers(role, old, new, || Ok(()))
    }
    pub(crate) fn save_checked_providers(
        &self,
        role: Role,
        old: &Settings,
        new: &Settings,
        guard: impl Fn() -> Result<()>,
    ) -> Result<()> {
        require(role, false)?;
        guard()?;
        let _lock = team::exclusive(&self.root.join("terrain-services.lock"))?;
        if self.providers(role)? != *old {
            return Err("Réglages modifiés. Relisez les fournisseurs.");
        }
        new.validate()?;
        let data = sealed(&Saved {
            site: self.scope().into(),
            settings: new.clone(),
        })?;
        if data.len() > 16384 {
            return Err(BAD);
        }
        team::write_checked(&self.root.join("terrain-services.v1"), &data, true, guard)
    }
}
#[derive(PartialEq, Debug)]
struct Leg {
    km: f64,
    minutes: f64,
}
#[derive(Clone, Debug, PartialEq)]
struct Forecast {
    code: Option<f64>,
    low: Option<f64>,
    high: Option<f64>,
    rain: Option<f64>,
}
fn number(v: &Value, min: f64, max: f64) -> Option<f64> {
    v.as_f64().filter(|n| (min..=max).contains(n))
}
fn legs(v: &Value, n: usize) -> Result<Vec<Leg>> {
    if v["code"] != "Ok" || v["routes"].as_array().is_none_or(|a| a.is_empty()) {
        return Err("Le fournisseur routier n’a pas trouvé de route valide pour ces coordonnées.");
    }
    let data = v["routes"][0]["legs"]
        .as_array()
        .filter(|items| items.len() == n)
        .ok_or("Le nombre de segments routiers reçus ne correspond pas au parcours.")?;
    data.iter()
        .map(|item| {
            let invalid = "Une distance ou durée routière est absente ou invalide.";
            Ok(Leg {
                km: number(&item["distance"], 0., 50_000_000.).ok_or(invalid)? / 1000.,
                minutes: number(&item["duration"], 0., 2_592_000.).ok_or(invalid)? / 60.,
            })
        })
        .collect()
}
fn forecast(v: &Value, day: &str) -> Result<Forecast> {
    let d = &v["daily"];
    if !d["time"]
        .as_array()
        .is_some_and(|a| a.len() == 1 && a[0] == day)
    {
        return Err("La date des prévisions ne correspond pas à la visite.");
    }
    let read = |field: &str, min, max| {
        d[field]
            .as_array()
            .filter(|a| a.len() == 1)
            .and_then(|a| number(&a[0], min, max))
    };
    let code = read("weather_code", 0., 99.).filter(|n| n.fract() == 0.);
    let low = read("temperature_2m_min", -100., 70.);
    let high = read("temperature_2m_max", -100., 70.);
    let rain = read("precipitation_probability_max", 0., 100.);
    if [code, low, high, rain].iter().all(Option::is_none) {
        return Err("Le fournisseur ne contient aucune prévision exploitable pour cette date.");
    }
    Ok(Forecast {
        code,
        low,
        high,
        rain,
    })
}
fn coordinates(p: &Place) -> Result<(f64, f64)> {
    p.lat
        .zip(p.lon)
        .filter(|(lat, lon)| (-90.0..=90.0).contains(lat) && (-180.0..=180.0).contains(lon))
        .ok_or("Renseignez les coordonnées du départ et de chaque étape avant le calcul routier.")
}
pub struct Plan {
    base: Url,
    profile: String,
    day: Option<String>,
    points: Vec<Place>,
}
impl Plan {
    pub fn new(settings: &Settings, points: Vec<Place>, day: Option<&str>) -> Result<Self> {
        settings.validate()?;
        if !(2..=250).contains(&points.len()) {
            return Err(
                "Préparez une tournée de 2 à 250 repères avant de consulter un fournisseur.",
            );
        }
        for p in &points {
            coordinates(p)?;
        }
        if let Some(d) = day
            && (d.len() != 10
                || d.starts_with("0000")
                || chrono::NaiveDate::parse_from_str(d, "%Y-%m-%d").is_err())
        {
            return Err("Indiquez le jour de visite au format AAAA-MM-JJ.");
        }
        let target = if day.is_some() {
            &settings.weather_endpoint
        } else {
            &settings.routing_endpoint
        };
        if target.is_empty() {
            return Err("Renseignez l’adresse du fournisseur dans les réglages de la carte.");
        }
        Ok(Self {
            base: endpoint(target)?,
            profile: settings.routing_profile.clone(),
            day: day.map(str::to_owned),
            points,
        })
    }
    pub fn consent(&self) -> String {
        let what = match &self.day {
            None => format!(
                "le profil routier {} et les coordonnées dans l’ordre de la tournée",
                self.profile
            ),
            Some(d) => format!("la date {d} et les coordonnées des visites"),
        };
        let alert = if self.base.scheme() == "http" {
            "\nAttention, transport HTTP en clair."
        } else {
            ""
        };
        format!(
            "Autoriser une fois l’envoi de {what} pour {} lieux à ce fournisseur ?\n{}\nAucun titre, nom, numéro ou cookie GLPI ne sera envoyé.{alert}",
            self.points.len(),
            self.base
        )
    }
    pub fn execute(&self, allowed: impl Fn() -> bool) -> Result<String> {
        self.run(allowed, |url| {
            pilot_desktop::fetch_terrain(
                url.host_str().ok_or(ADDRESS)?,
                url.port_or_known_default().ok_or(ADDRESS)?,
                url.scheme() == "https",
                &url[url::Position::BeforePath..],
            )
            .ok_or(REFUSED)
        })
    }
    fn run(
        &self,
        allowed: impl Fn() -> bool,
        mut get: impl FnMut(&Url) -> Result<Vec<u8>>,
    ) -> Result<String> {
        let start = Instant::now();
        let base = self.base.as_str().trim_end_matches('/');
        let check = || {
            if !allowed() {
                return Err(if self.day.is_some() {
                    "Autorisez explicitement l’envoi des coordonnées et dates avant la météo terrain."
                } else {
                    DENIED
                });
            }
            if start.elapsed() >= Duration::from_secs(120) {
                return Err("Délai terrain dépassé.");
            }
            Ok(())
        };
        let mut read = |suffix: String| -> Result<Value> {
            check()?;
            let url = Url::parse(&format!("{base}{suffix}")).map_err(|_| ADDRESS)?;
            if url.origin() != self.base.origin() {
                return Err(ADDRESS);
            }
            let data = get(&url)?;
            check()?;
            if data.len() > LIMIT {
                return Err("La réponse du fournisseur terrain est trop volumineuse.");
            }
            serde_json::from_slice(&data)
                .map_err(|_| "Le fournisseur terrain a renvoyé un document invalide.")
        };
        let mut lines = vec![format!("Fournisseur • {}", self.base)];
        if let Some(day) = &self.day {
            let mut cache = BTreeMap::new();
            for point in &self.points {
                let (lat, lon) = coordinates(point)?;
                let key = format!(
                    "?latitude={lat}&longitude={lon}&start_date={day}&end_date={day}&timezone=auto&daily=weather_code,temperature_2m_min,temperature_2m_max,precipitation_probability_max"
                );
                if !cache.contains_key(&key) {
                    cache.insert(key.clone(), forecast(&read(key.clone())?, day)?);
                }
                let w = &cache[&key];
                let show = |v: Option<f64>| v.map(|n| n.to_string()).unwrap_or("—".into());
                lines.push(format!(
                    "{} • {day} • code {} • min {} °C • max {} °C • pluie {} %",
                    point.name,
                    show(w.code),
                    show(w.low),
                    show(w.high),
                    show(w.rain)
                ));
            }
        } else {
            let mut total = Leg {
                km: 0.,
                minutes: 0.,
            };
            for start in (0..self.points.len() - 1).step_by(99) {
                let group = &self.points[start..self.points.len().min(start + 100)];
                let pairs = group
                    .iter()
                    .map(|p| coordinates(p).map(|(lat, lon)| format!("{lon},{lat}")))
                    .collect::<Result<Vec<_>>>()?
                    .join(";");
                let data = read(format!(
                    "/route/v1/{}/{pairs}?overview=false&steps=false&alternatives=false",
                    self.profile
                ))?;
                for (pair, leg) in group.windows(2).zip(legs(&data, group.len() - 1)?) {
                    lines.push(format!(
                        "{} → {} • {:.2} km • {:.1} min",
                        pair[0].name, pair[1].name, leg.km, leg.minutes
                    ));
                    total.km += leg.km;
                    total.minutes += leg.minutes;
                }
            }
            lines.push(format!(
                "Total • {:.2} km • {:.1} min",
                total.km, total.minutes
            ));
        }
        check()?;
        Ok(lines.join("\r\n"))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::cell::Cell;
    fn sample() -> Value {
        serde_json::from_str(include_str!("../../../parity/services.json")).unwrap()
    }
    fn settings() -> Settings {
        serde_json::from_value(sample()["saved"].clone()).unwrap()
    }
    fn point(lat: f64, lon: f64) -> Place {
        Place {
            id: "42".into(),
            name: "Ne pas transmettre".into(),
            lat: Some(lat),
            lon: Some(lon),
        }
    }
    #[test]
    fn providers_settings_reference() {
        let data = sample();
        assert_eq!(
            serde_json::to_value(Settings::default()).unwrap(),
            data["defaults"]
        );
        assert_eq!(
            serde_json::to_value(Settings::parse(&data["saved"].to_string()).unwrap()).unwrap(),
            data["saved"]
        );
        for case in data["cases"].as_array().unwrap() {
            assert_eq!(
                Settings::parse(&case["proposal"].to_string()).err(),
                case["failure"].as_str()
            )
        }
    }
    #[test]
    fn providers_reference_requests_errors_values_and_consent() {
        for case in sample()["responses"].as_array().unwrap() {
            let mode = case["mode"].as_str().unwrap();
            let weather = matches!(mode, "weather" | "partial" | "empty" | "wrongDay");
            let destination = point(48.85, 2.35);
            let points = if weather {
                vec![destination.clone(), destination]
            } else {
                vec![point(48.8, 2.3), destination]
            };
            let plan = Plan::new(&settings(), points, weather.then_some("2026-10-26")).unwrap();
            let body = case["body"].as_str().unwrap();
            let mut calls = 0;
            let response = plan.run(
                || mode != "denied",
                |target| {
                    calls += 1;
                    assert_eq!(target.as_str(), case["request"]);
                    assert!(!target.as_str().contains("transmettre"));
                    if mode == "redirect" {
                        return Err(REFUSED);
                    }
                    Ok(body.as_bytes().to_vec())
                },
            );
            assert_eq!(calls, usize::from(mode != "denied"));
            if mode == "redirect" {
                assert!(case["failure"].is_string());
                assert_eq!(response, Err(REFUSED));
                continue;
            }
            if let Some(reason) = case["failure"].as_str() {
                assert_eq!(response, Err(reason));
                continue;
            }
            let raw: Value = serde_json::from_str(body).unwrap();
            let expected = &case["result"];
            if weather {
                let got = forecast(&raw, "2026-10-26").unwrap();
                assert_eq!(
                    got,
                    Forecast {
                        code: expected["WeatherCode"].as_f64(),
                        low: expected["MinimumCelsius"].as_f64(),
                        high: expected["MaximumCelsius"].as_f64(),
                        rain: expected["RainProbabilityPercent"].as_f64()
                    }
                );
                assert_eq!(response.unwrap().matches("code 61").count(), 2);
            } else {
                assert_eq!(
                    legs(&raw, 1).unwrap(),
                    [Leg {
                        km: expected["DistanceKm"].as_f64().unwrap(),
                        minutes: expected["DurationMinutes"].as_f64().unwrap()
                    }]
                );
                assert!(response.unwrap().contains("1.20 km • 10.0 min"));
            }
        }
    }
    #[test]
    fn providers_windows_store_scope_rights_and_stale_settings() {
        let dir = std::env::temp_dir().join(team::guid().unwrap());
        std::fs::create_dir(&dir).unwrap();
        {
            let store = Store::open(&dir, "https://a.invalid/", Role::Tech).unwrap();
            let defaults = store.providers(Role::Tech).unwrap();
            assert!(store.providers(Role::User).is_err());
            assert!(
                store
                    .save_providers(Role::User, &defaults, &settings())
                    .is_err()
            );
            store
                .save_providers(Role::Tech, &defaults, &settings())
                .unwrap();
            assert!(
                store
                    .save_providers(Role::Tech, &defaults, &defaults)
                    .is_err()
            );
            let file = store.root.join("terrain-services.v1");
            assert!(
                !String::from_utf8_lossy(&std::fs::read(&file).unwrap()).contains("route.example")
            );
            let second = Store::open(&dir, "https://b.invalid/", Role::Tech).unwrap();
            assert_eq!(second.providers(Role::Tech).unwrap(), defaults);
            std::fs::copy(file, second.root.join("terrain-services.v1")).unwrap();
            assert!(second.providers(Role::Tech).is_err());
        }
        assert_eq!(
            Store::open(&dir, "https://a.invalid/", Role::Tech)
                .unwrap()
                .providers(Role::Tech)
                .unwrap(),
            settings()
        );
        std::fs::remove_dir_all(&dir).unwrap();
    }
    #[test]
    fn providers_batches_overlap_on_one_stop_and_abort_without_partial_result() {
        let points = (0..201)
            .map(|i| point(5., (i - 100) as f64))
            .collect::<Vec<_>>();
        let plan = Plan::new(&settings(), points, None).unwrap();
        let mut lengths = vec![];
        let report = plan
            .run(
                || true,
                |u| {
                    let n = u.path().split(';').count();
                    lengths.push(n);
                    Ok(format!(
                        r#"{{"code":"Ok","routes":[{{"legs":[{}]}}]}}"#,
                        vec![r#"{"distance":1000,"duration":60}"#; n - 1].join(",")
                    )
                    .into_bytes())
                },
            )
            .unwrap();
        assert_eq!(lengths, [100, 100, 3]);
        assert!(report.ends_with("200.00 km • 200.0 min"));
        let live = Cell::new(true);
        assert_eq!(
            plan.run(
                || live.get(),
                |_| {
                    live.set(false);
                    Ok(vec![])
                }
            ),
            Err(DENIED)
        );
        assert!(plan.run(|| true, |_| Ok(vec![b' '; LIMIT + 1])).is_err());
        assert!(plan.run(|| true, |_| Ok(b"html".to_vec())).is_err());
        for day in ["2026-02-29", "2026-01-02&x", "0000-01-01"] {
            assert!(Plan::new(&settings(), plan.points.clone(), Some(day)).is_err())
        }
    }
}
