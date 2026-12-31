//! Fournisseurs terrain opt-in : itinéraire OSRM v5 et météo Open-Meteo.
//! Seules les coordonnées (et la date de visite pour la météo) partent dans
//! les URL. Aucun titre, nom, adresse libre, note, ticket, cookie ni secret.
//! Aucun verrou pendant les requêtes : le transport est injecté et la
//! revalidation est appelée avant et après chaque GET.
use super::*;
use crate::workspace::providers::{Settings, endpoint};
#[cfg(test)]
mod tests;
use serde_json::{Value, json};
use std::collections::BTreeMap;
use url::Url;

const ADDRESS: &str = "L’adresse du fournisseur doit être HTTP(S), sans identifiant, paramètre ni fragment. Utiliser un service autorisé.";
const LIMIT: usize = 2 * 1024 * 1024;
const ROUTING_CONSENT: &str =
    "Autorisez explicitement l’envoi des coordonnées avant le calcul routier.";
const WEATHER_CONSENT: &str =
    "Autorisez explicitement l’envoi des coordonnées et dates avant la météo terrain.";
const ENDPOINT_CHANGED: &str = "L’adresse a changé depuis l’autorisation. Confirmez l’adresse affichée avant de relancer la demande.";
const ROUTING_COORDS: &str =
    "Renseignez les coordonnées du départ et de chaque étape avant le calcul routier.";
const ROUTE_NOT_FOUND: &str =
    "Le fournisseur routier n’a pas trouvé de route valide pour ces coordonnées.";
const LEG_COUNT: &str = "Le nombre de segments routiers reçus ne correspond pas au parcours.";
const LEG_INVALID: &str = "Une distance ou durée routière est absente ou invalide.";
const DATE_MISMATCH: &str = "La date des prévisions ne correspond pas à la visite.";
const NO_FORECAST: &str =
    "Le fournisseur ne contient aucune prévision exploitable pour cette date.";
const NO_WEATHER: &str = "Aucune étape ne possède les coordonnées nécessaires à la météo.";
const INVALID_DOCUMENT: &str = "Le fournisseur terrain a renvoyé un document invalide.";
const TOO_LARGE: &str = "La réponse terrain dépasse 2 Mio.";

pub(super) trait Get {
    fn get(&mut self, url: &str, maximum: usize) -> Local<Vec<u8>>;
}

fn coords_of(pt: &super::schedule::Pt) -> Option<(f64, f64)> {
    let lat = pt.lat?;
    let lon = pt.lon?;
    if (-90.0..=90.0).contains(&lat) && (-180.0..=180.0).contains(&lon) {
        Some((lat, lon))
    } else {
        None
    }
}

fn number_field(v: &Value, name: &str, min: f64, max: f64) -> Option<f64> {
    v.get(name)?
        .as_f64()
        .filter(|n| n.is_finite() && (min..=max).contains(n))
}

fn depth(v: &Value) -> usize {
    match v {
        Value::Object(map) => 1 + map.values().map(depth).max().unwrap_or(0),
        Value::Array(items) => 1 + items.iter().map(depth).max().unwrap_or(0),
        _ => 0,
    }
}

fn parse_document(bytes: &[u8]) -> Local<Value> {
    let value: Value = serde_json::from_slice(bytes).map_err(|_| INVALID_DOCUMENT)?;
    if depth(&value) > 32 {
        return Err(INVALID_DOCUMENT);
    }
    Ok(value)
}

fn get_json<T, F>(transport: &mut T, revalidate: &mut F, url: &str) -> Local<Value>
where
    T: Get,
    F: FnMut() -> Local<()>,
{
    revalidate()?;
    let bytes = transport.get(url, LIMIT)?;
    revalidate()?;
    if bytes.len() > LIMIT {
        return Err(TOO_LARGE);
    }
    parse_document(&bytes)
}

#[derive(Clone)]
struct Batch {
    day: String,
    technician: String,
    url: String,
    // (fromStop, toStop, coordinateFingerprint)
    pairs: Vec<(String, String, String)>,
}

struct WeatherRequest {
    url: String,
    day: String,
}

struct WeatherEntry {
    stop_id: String,
    day: String,
    place: String,
    request: usize,
    fingerprint: String,
}

struct Forecast {
    code: Option<i64>,
    low: Option<f64>,
    high: Option<f64>,
    rain: Option<f64>,
    at: String,
}

fn decode_forecast(root: &Value, day: &str) -> Local<Forecast> {
    let daily = root
        .get("daily")
        .and_then(Value::as_object)
        .ok_or(DATE_MISMATCH)?;
    daily
        .get("time")
        .and_then(Value::as_array)
        .filter(|items| items.len() == 1 && items[0].as_str() == Some(day))
        .ok_or(DATE_MISMATCH)?;
    let read = |name: &str, min: f64, max: f64| -> Option<f64> {
        daily
            .get(name)
            .and_then(Value::as_array)
            .filter(|items| items.len() == 1)
            .and_then(|items| items[0].as_f64())
            .filter(|n| n.is_finite() && (min..=max).contains(n))
    };
    let code = read("weather_code", 0.0, 99.0)
        .filter(|n| n.fract() == 0.0)
        .map(|n| n as i64);
    let low = read("temperature_2m_min", -100.0, 70.0);
    let high = read("temperature_2m_max", -100.0, 70.0);
    let rain = read("precipitation_probability_max", 0.0, 100.0);
    if code.is_none() && low.is_none() && high.is_none() && rain.is_none() {
        return Err(NO_FORECAST);
    }
    Ok(Forecast {
        code,
        low,
        high,
        rain,
        at: crate::team::stamp(),
    })
}

pub(super) struct Prepared {
    routing: bool,
    // URL absolue normalisée : valeur attendue dans `consentEndpoint`.
    endpoint: String,
    // `GetLeftPart(UriPartial.Path)` : schéma, hôte, port éventuel et chemin.
    provider: String,
    dialog: String,
    tour: Value,
    batches: Vec<Batch>,
    weather_requests: Vec<WeatherRequest>,
    weather_entries: Vec<WeatherEntry>,
}

impl Prepared {
    pub(super) fn dialog(&self) -> &str {
        &self.dialog
    }
    pub(super) fn consent_endpoint(&self) -> &str {
        &self.endpoint
    }
    pub(super) fn routing(&self) -> bool {
        self.routing
    }
    pub(super) fn urls(&self) -> Vec<&str> {
        if self.routing {
            self.batches.iter().map(|b| b.url.as_str()).collect()
        } else {
            self.weather_requests
                .iter()
                .map(|r| r.url.as_str())
                .collect()
        }
    }
}

pub(super) fn prepare(
    tour: &Value,
    ctx: &Context<'_>,
    src: &Source,
    a: &Value,
    routing: bool,
) -> Local<Prepared> {
    // Les points viennent du référentiel effectif via schedule ; les lignes
    // du relevé ne sont pas transmises.
    if !flag(a, "consent", false)? {
        return Err(
            "Autorisez explicitement l’envoi des coordonnées et des dates au fournisseur choisi pour cette demande.",
        );
    }
    if src.info["sourceKey"] != tour["sourceKey"] {
        return Err(journal::CHANGED);
    }
    validate_tour(tour)?;
    let settings = Settings::original(&a["settings"])?;
    let view = settings.view();
    let routing_endpoint = view["routingEndpoint"].as_str().unwrap_or("").to_owned();
    let profile = view["routingProfile"]
        .as_str()
        .unwrap_or("driving")
        .to_owned();
    let weather_endpoint = view["weatherEndpoint"].as_str().unwrap_or("").to_owned();
    let raw_endpoint = if routing {
        &routing_endpoint
    } else {
        &weather_endpoint
    };
    let base_url = endpoint(raw_endpoint)?;
    let provider = base_url.as_str().to_owned();
    if text(a, "consentEndpoint", 1000)? != provider {
        return Err(ENDPOINT_CHANGED);
    }
    let base = base_url.as_str().trim_end_matches('/').to_owned();
    let (cities, sites) = super::schedule::build_maps(ctx.effective);
    let http_note = if base_url.scheme() == "http" {
        "\nAttention, transport HTTP en clair."
    } else {
        ""
    };
    let mut batches: Vec<Batch> = Vec::new();
    let mut weather_requests: Vec<WeatherRequest> = Vec::new();
    let mut weather_entries: Vec<WeatherEntry> = Vec::new();
    let dialog = if routing {
        let mut groups: Vec<(String, String, Vec<&Value>)> = Vec::new();
        for stop in rows(tour, "stops")? {
            let day = if s(stop, "date").is_empty() {
                s(tour, "date").to_owned()
            } else {
                s(stop, "date").to_owned()
            };
            let tech = if s(stop, "technicianKey").is_empty() {
                s(tour, "technicianKey").to_owned()
            } else {
                s(stop, "technicianKey").to_owned()
            };
            if let Some(group) = groups.iter_mut().find(|g| g.0 == day && g.1 == tech) {
                group.2.push(stop);
            } else {
                groups.push((day, tech, vec![stop]));
            }
        }
        for (day, tech, group_stops) in &groups {
            let mut points: Vec<(String, super::schedule::Pt)> =
                Vec::with_capacity(group_stops.len() + 2);
            points.push((
                "start".to_owned(),
                super::schedule::pt_value(&tour["start"]),
            ));
            for stop in group_stops {
                let pt = super::schedule::point_for(
                    &super::schedule::place_key_of_stop(stop),
                    &cities,
                    &sites,
                );
                points.push((s(stop, "id").to_owned(), pt));
            }
            let end_pt = super::schedule::pt_value(&tour["end"]);
            if end_pt.lat.is_some() {
                points.push(("end".to_owned(), end_pt));
            }
            let mut checked: Vec<(String, f64, f64)> = Vec::with_capacity(points.len());
            for (id, pt) in &points {
                let (lat, lon) = coords_of(pt).ok_or(ROUTING_COORDS)?;
                checked.push((id.clone(), lat, lon));
            }
            let mut start = 0usize;
            while start < checked.len().saturating_sub(1) {
                let batch_end = (start + 100).min(checked.len());
                let coordinates = checked[start..batch_end]
                    .iter()
                    .map(|(_, lat, lon)| {
                        format!(
                            "{},{}",
                            schedule::coordinate(*lon),
                            schedule::coordinate(*lat)
                        )
                    })
                    .collect::<Vec<_>>()
                    .join(";");
                let url = format!(
                    "{base}/route/v1/{profile}/{coordinates}?overview=false&steps=false&alternatives=false"
                );
                if Url::parse(&url).map_err(|_| ADDRESS)?.origin() != base_url.origin() {
                    return Err(ADDRESS);
                }
                let mut pairs: Vec<(String, String, String)> =
                    Vec::with_capacity(batch_end - start - 1);
                for i in start..batch_end - 1 {
                    pairs.push((
                        points[i].0.clone(),
                        points[i + 1].0.clone(),
                        super::schedule::coord_fp(&points[i].1, &points[i + 1].1),
                    ));
                }
                batches.push(Batch {
                    day: day.clone(),
                    technician: tech.clone(),
                    url,
                    pairs,
                });
                start += 99;
            }
        }
        let segments: usize = batches.iter().map(|b| b.pairs.len()).sum();
        format!(
            "Autoriser une fois l’envoi des coordonnées et du profil routier {profile} pour {segments} segments à ce fournisseur ?\n{provider}\nAucun titre, nom, adresse libre, note, numéro de ticket ou cookie GLPI ne sera envoyé.{http_note}"
        )
    } else {
        let mut index: BTreeMap<(u64, u64, String), usize> = BTreeMap::new();
        for stop in rows(tour, "stops")? {
            let day = if s(stop, "date").is_empty() {
                s(tour, "date").to_owned()
            } else {
                s(stop, "date").to_owned()
            };
            let pt = super::schedule::point_for(
                &super::schedule::place_key_of_stop(stop),
                &cities,
                &sites,
            );
            let Some((lat, lon)) = coords_of(&pt) else {
                continue;
            };
            let place =
                super::schedule::location(s(stop, "cityId"), s(stop, "siteId"), &cities, &sites).0;
            let fingerprint = super::schedule::coord_fp(&pt, &pt);
            let key = (lat.to_bits(), lon.to_bits(), day.clone());
            let request = if let Some(&idx) = index.get(&key) {
                idx
            } else {
                let (lat, lon) = (schedule::coordinate(lat), schedule::coordinate(lon));
                let url = format!(
                    "{base}?latitude={lat}&longitude={lon}&start_date={day}&end_date={day}&timezone=auto&daily=weather_code,temperature_2m_min,temperature_2m_max,precipitation_probability_max"
                );
                if Url::parse(&url).map_err(|_| ADDRESS)?.origin() != base_url.origin() {
                    return Err(ADDRESS);
                }
                let idx = weather_requests.len();
                weather_requests.push(WeatherRequest {
                    url,
                    day: day.clone(),
                });
                index.insert(key, idx);
                idx
            };
            weather_entries.push(WeatherEntry {
                stop_id: s(stop, "id").to_owned(),
                day,
                place,
                request,
                fingerprint,
            });
        }
        if weather_entries.is_empty() {
            return Err(NO_WEATHER);
        }
        format!(
            "Autoriser une fois l’envoi des coordonnées et des dates de visite pour {} étapes à ce fournisseur ?\n{provider}\nAucun titre, nom, adresse libre, note, numéro de ticket ou cookie GLPI ne sera envoyé.{http_note}",
            weather_entries.len()
        )
    };
    Ok(Prepared {
        routing,
        endpoint: provider.clone(),
        provider,
        dialog,
        tour: tour.clone(),
        batches,
        weather_requests,
        weather_entries,
    })
}

pub(super) fn execute(
    prepared: Prepared,
    consent: bool,
    confirmed_endpoint: &str,
    transport: &mut impl Get,
    mut revalidate: impl FnMut() -> Local<()>,
) -> Local<Value> {
    if !consent {
        return Err(if prepared.routing {
            ROUTING_CONSENT
        } else {
            WEATHER_CONSENT
        });
    }
    if confirmed_endpoint != prepared.endpoint {
        return Err(ENDPOINT_CHANGED);
    }
    validate_tour(&prepared.tour)?;
    if prepared.routing {
        let mut legs = Vec::new();
        for batch in &prepared.batches {
            let root = get_json(transport, &mut revalidate, &batch.url)?;
            if root.get("code").and_then(Value::as_str) != Some("Ok") {
                return Err(ROUTE_NOT_FOUND);
            }
            let routes = root
                .get("routes")
                .and_then(Value::as_array)
                .filter(|items| !items.is_empty())
                .ok_or(ROUTE_NOT_FOUND)?;
            let received = routes[0]
                .get("legs")
                .and_then(Value::as_array)
                .filter(|items| items.len() == batch.pairs.len())
                .ok_or(LEG_COUNT)?;
            let stamp = crate::team::stamp();
            for (pair, leg) in batch.pairs.iter().zip(received.iter()) {
                let distance =
                    number_field(leg, "distance", 0.0, 50_000_000.0).ok_or(LEG_INVALID)?;
                let duration =
                    number_field(leg, "duration", 0.0, 2_592_000.0).ok_or(LEG_INVALID)?;
                legs.push(json!({
                    "day": batch.day,
                    "technicianKey": batch.technician,
                    "fromStop": pair.0,
                    "toStop": pair.1,
                    "coordinateFingerprint": pair.2,
                    "distanceKm": distance / 1000.0,
                    "durationMinutes": duration / 60.0,
                    "provider": prepared.provider,
                    "retrievedAt": stamp
                }));
            }
        }
        let mut out = prepared.tour.clone();
        out["roadLegs"] = json!(legs);
        validate_tour(&out)?;
        Ok(out)
    } else {
        let mut forecasts = Vec::with_capacity(prepared.weather_requests.len());
        for request in &prepared.weather_requests {
            let root = get_json(transport, &mut revalidate, &request.url)?;
            forecasts.push(decode_forecast(&root, &request.day)?);
        }
        if prepared.weather_entries.is_empty() {
            return Err(NO_WEATHER);
        }
        let mut observations = Vec::with_capacity(prepared.weather_entries.len());
        for entry in &prepared.weather_entries {
            let forecast = &forecasts[entry.request];
            observations.push(json!({
                "stopId": entry.stop_id,
                "day": entry.day,
                "place": entry.place,
                "weatherCode": forecast.code,
                "minimumCelsius": forecast.low,
                "maximumCelsius": forecast.high,
                "rainProbabilityPercent": forecast.rain,
                "provider": prepared.provider,
                "retrievedAt": forecast.at,
                "coordinateFingerprint": entry.fingerprint
            }));
        }
        let mut out = prepared.tour.clone();
        out["weather"] = json!(observations);
        validate_tour(&out)?;
        Ok(out)
    }
}
