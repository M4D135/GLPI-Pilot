//! Reference places only. No ticket extraction, external tile service or geocoder.
use glpi_pilot::context::plain;
use serde::{Deserialize, Serialize};
use std::collections::BTreeSet;

pub mod draft;
enum Location<'a> {
    Known(&'a Place),
    Ambiguous,
    Unknown,
}
pub type Result<T> = std::result::Result<T, &'static str>;
const INVALID: &str = "Référence invalide. Vérifiez le nom du lieu, la latitude et la longitude.";
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(deny_unknown_fields)]
pub struct Place {
    pub id: String,
    pub name: String,
    pub lat: Option<f64>,
    pub lon: Option<f64>,
}
#[derive(Default, Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(deny_unknown_fields)]
pub struct Atlas {
    pub places: Vec<Place>,
    pub tour: Vec<String>,
    #[serde(default, skip_serializing_if = "draft::Catalog::empty")]
    catalog: draft::Catalog,
}
impl Place {
    fn validate(&self) -> Result<()> {
        if self.id.trim().is_empty()
            || self.id.trim() != self.id
            || self.id.contains(',')
            || self.id.len() > 128
            || self.name.trim().is_empty()
            || self.name.len() > 300
            || self
                .name
                .chars()
                .chain(self.id.chars())
                .any(|c| c.is_control() || c == ';')
            || !matches!((self.lat, self.lon), (None, None))
                && !matches!((self.lat,self.lon),(Some(lat),Some(lon)) if (-90.0..=90.0).contains(&lat)&&(-180.0..=180.0).contains(&lon))
        {
            return Err(INVALID);
        }
        Ok(())
    }
    fn parse(name: &str, id: &str, lat: &str, lon: &str) -> Result<Self> {
        let value = |s: &str| {
            if s.trim().is_empty() {
                Ok(None)
            } else {
                s.trim()
                    .strip_prefix('\'')
                    .unwrap_or(s.trim())
                    .replace(',', ".")
                    .parse::<f64>()
                    .map(Some)
                    .map_err(|_| INVALID)
            }
        };
        let p = Self {
            name: name.trim().into(),
            id: id.trim().into(),
            lat: value(lat)?,
            lon: value(lon)?,
        };
        p.validate()?;
        Ok(p)
    }
}
impl Atlas {
    pub fn has_catalog(&self) -> bool {
        !self.catalog.empty()
    }
    pub fn validate(&self) -> Result<()> {
        if self.places.len() > 8000 || self.tour.len() > 250 {
            return Err(INVALID);
        }
        self.catalog.verify_map(&self.places)?;
        let mut ids = BTreeSet::new();
        for p in &self.places {
            p.validate()?;
            if !ids.insert(&p.id) {
                return Err(INVALID);
            }
        }
        let mut seen = BTreeSet::new();
        for key in &self.tour {
            if !seen.insert(key) || !self.places.iter().any(|p| p.id == *key && p.lat.is_some()) {
                return Err(INVALID);
            }
        }
        Ok(())
    }
    pub fn select(&self, filter: &str) -> Vec<Place> {
        let query = plain(filter);
        self.places
            .iter()
            .filter(|p| plain(&p.name).contains(&query) || plain(&p.id).contains(&query))
            .cloned()
            .collect()
    }
    pub fn stops(&self) -> Vec<Place> {
        self.tour
            .iter()
            .filter_map(|id| self.places.iter().find(|p| p.id == *id))
            .cloned()
            .collect()
    }
    pub fn route(&mut self, ids: &str) -> Result<()> {
        let tour = ids
            .split([',', ';', '\n'])
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .map(String::from)
            .collect::<Vec<_>>();
        let old = std::mem::replace(&mut self.tour, tour);
        if self.tour.len() < 2 || self.validate().is_err() {
            self.tour = old;
            return Err("Choisissez de 2 à 250 identifiants distincts avec coordonnées.");
        }
        Ok(())
    }
    pub fn enter(&mut self, input: &str) -> Result<()> {
        let fields = input.split(';').map(str::trim).collect::<Vec<_>>();
        let [id, name, lat, lon] = &fields[..] else {
            return Err("Saisir identifiant ; lieu ; latitude ; longitude");
        };
        let place = Place::parse(name, id, lat, lon)?;
        let mut next = self.clone();
        if let Some(i) = next.places.iter().position(|p| p.id == place.id) {
            next.places[i] = place
        } else {
            next.places.push(place)
        }
        next.validate()?;
        *self = next;
        Ok(())
    }

    pub fn group_page(
        &self,
        columns: &[String],
        rows: &[Vec<String>],
        source: &str,
    ) -> Result<(Vec<Place>, String)> {
        use std::collections::BTreeMap;
        let mut counts = BTreeMap::new();
        let (mut missing, mut ambiguous, mut unknown) = (0, 0, 0);
        for found in self.page_locations(columns, rows, source)? {
            match found {
                Location::Known(place) if place.lat.is_some() => {
                    *counts.entry(&place.id).or_insert(0usize) += 1
                }
                Location::Known(_) => missing += 1,
                Location::Ambiguous => ambiguous += 1,
                Location::Unknown => unknown += 1,
            }
        }
        let mut result = Vec::new();
        for p in &self.places {
            if let Some(n) = counts.get(&p.id) {
                let mut row = p.clone();
                row.name = format!("{} • {n} ticket(s)", p.name);
                result.push(row)
            }
        }
        let summary = format!(
            "{} tickets • {ambiguous} ambigus • {missing} sans coordonnées • {unknown} sans correspondance",
            rows.len()
        );
        Ok((result, summary))
    }
    fn page_locations(
        &self,
        columns: &[String],
        rows: &[Vec<String>],
        source: &str,
    ) -> Result<Vec<Location<'_>>> {
        use std::collections::BTreeMap;
        let sources: Vec<_> = columns
            .iter()
            .enumerate()
            .filter(|(_, name)| {
                let key = plain(name);
                matches!(
                    key.as_str(),
                    "lieu" | "localisation" | "location" | "ville" | "city" | "site"
                ) && (source.is_empty() || key == plain(source))
            })
            .map(|(i, _)| i)
            .collect();
        let [column] = sources[..] else {
            return Err("Indiquez une seule colonne de lieu présente sur cette page.");
        };
        let mut index = BTreeMap::new();
        for p in &self.places {
            index
                .entry(plain(&p.name))
                .and_modify(|v| *v = None)
                .or_insert(Some(p));
        }
        rows.iter()
            .map(|row| {
                let value = plain(row.get(column).ok_or(INVALID)?);
                Ok(match index.get(&value) {
                    Some(Some(p)) => Location::Known(p),
                    Some(None) => Location::Ambiguous,
                    None => Location::Unknown,
                })
            })
            .collect()
    }
    pub fn nearby(&self, input: &str) -> Result<Vec<Place>> {
        let (key, limit) = input.split_once(';').ok_or(INVALID)?;
        let km = limit
            .trim()
            .replace(',', ".")
            .parse::<f64>()
            .map_err(|_| INVALID)?;
        if !(0.0..=21000.).contains(&km) {
            return Err(INVALID);
        }
        let center = self
            .places
            .iter()
            .find(|p| p.id == key.trim() && p.lat.is_some())
            .ok_or(INVALID)?;
        let mut distances = Vec::new();
        for p in self.places.iter().filter(|p| p.lat.is_some()) {
            let d = distance(&[center.clone(), p.clone()]);
            if d <= km {
                let mut row = p.clone();
                row.name = format!("{} • {d:.1} km", row.name);
                distances.push((d, row));
            }
        }
        distances.sort_by(|a, b| a.0.total_cmp(&b.0));
        Ok(distances.into_iter().map(|(_, x)| x).collect())
    }
    pub fn import_json(&mut self, bytes: &[u8]) -> Result<usize> {
        let places: Vec<Place> = serde_json::from_slice(bytes).map_err(|_| INVALID)?;
        let new = Self {
            places,
            ..Self::default()
        };
        if new.places.is_empty() {
            return Err(INVALID);
        }
        new.validate()?;
        *self = new;
        Ok(self.places.len())
    }
    pub fn import(&mut self, text: &str) -> Result<usize> {
        let rows = csv(text.trim_start_matches('\u{feff}'))?;
        let header = rows.first().ok_or(INVALID)?;
        let col = |name: &str| header.iter().position(|s| s == name).ok_or(INVALID);
        let (kind, id, name, lat, lon) = (
            col("Type")?,
            col("Id")?,
            col("Nom")?,
            col("Latitude")?,
            col("Longitude")?,
        );
        if header.iter().collect::<BTreeSet<_>>().len() != header.len() {
            return Err(INVALID);
        }
        let mut next = Vec::new();
        for row in rows.iter().skip(1) {
            if row.len() != header.len() {
                return Err(INVALID);
            }
            if row[kind] == "Bâtiment" {
                continue;
            }
            let prefix = match row[kind].as_str() {
                "Site" => "site",
                "Ville" => "city",
                _ => return Err(INVALID),
            };
            if row[id].is_empty() {
                return Err(INVALID);
            }
            next.push(Place::parse(
                &row[name],
                &format!("{prefix}:{}", row[id]),
                &row[lat],
                &row[lon],
            )?);
        }
        if next.is_empty() {
            return Err(INVALID);
        }
        let mut result = Self {
            places: next,
            ..Self::default()
        };
        result.validate()?;
        std::mem::swap(self, &mut result);
        Ok(self.places.len())
    }
}
fn csv(text: &str) -> Result<Vec<Vec<String>>> {
    csv_escaped(text, INVALID)
}
fn csv_escaped(text: &str, bad_text: &'static str) -> Result<Vec<Vec<String>>> {
    use base64::{Engine, engine::general_purpose::STANDARD};
    let mut list = Vec::new();
    let mut row = Vec::new();
    let mut s = String::new();
    let mut it = text.chars().peekable();
    let (mut quoted, mut end) = (false, false);
    while let Some(c) = it.next() {
        if quoted {
            if c == '"' {
                if it.peek() == Some(&'"') {
                    it.next();
                    s.push('"')
                } else {
                    quoted = false;
                    end = true
                }
            } else {
                s.push(c)
            }
        } else if matches!(c, ';' | '\n' | '\r') {
            if c == '\r' && it.peek() == Some(&'\n') {
                it.next();
            }
            let cell = if let Some(value) = s.strip_prefix("~glpi-text-v1:") {
                String::from_utf8(STANDARD.decode(value).map_err(|_| bad_text)?)
                    .map_err(|_| bad_text)?
            } else {
                std::mem::take(&mut s)
            };
            row.push(cell);
            s.clear();
            end = false;
            if c != ';' {
                list.push(std::mem::take(&mut row))
            }
        } else if end {
            return Err(INVALID);
        } else if c == '"' {
            if !s.is_empty() {
                return Err(INVALID);
            }
            quoted = true
        } else {
            s.push(c)
        }
        if row.len() > 100 || list.len() > 8001 || s.len() > 500_000 {
            return Err(INVALID);
        }
    }
    if quoted {
        return Err(INVALID);
    }
    if !row.is_empty() || !s.is_empty() || end {
        if let Some(value) = s.strip_prefix("~glpi-text-v1:") {
            s = String::from_utf8(STANDARD.decode(value).map_err(|_| bad_text)?)
                .map_err(|_| bad_text)?
        }
        row.push(s);
        list.push(row)
    }
    Ok(list)
}
fn mercator(lat: f64) -> f64 {
    let limit = std::f64::consts::PI.sinh().atan().to_degrees();
    lat.clamp(-limit, limit)
        .to_radians()
        .tan()
        .asinh()
        .to_degrees()
}
pub fn distance(points: &[Place]) -> f64 {
    points
        .windows(2)
        .filter_map(|pair| {
            let (a, b) = (&pair[0], &pair[1]);
            let (x, y) = (a.lat?.to_radians(), b.lat?.to_radians());
            let delta = (b.lon? - a.lon?).to_radians();
            let h = ((y - x) / 2.).sin().powi(2) + x.cos() * y.cos() * (delta / 2.).sin().powi(2);
            Some(12742.0 * h.clamp(0., 1.).sqrt().asin())
        })
        .sum()
}
pub struct Viewport {
    pub center: f64,
    mid_y: f64,
    scale: f64,
    w: f64,
    h: f64,
}
impl Viewport {
    pub fn fit(points: &[Place], width: i32, height: i32) -> Self {
        let (w, h) = (width.max(100) as f64, height.max(100) as f64);
        let mut xs = points.iter().filter_map(|p| p.lon).collect::<Vec<_>>();
        xs.sort_by(f64::total_cmp);
        let (mut center, mut span) = (0., 360.);
        for (i, &x) in xs.iter().enumerate() {
            let next = xs.get(i + 1).copied().unwrap_or(xs[0] + 360.);
            let size = 360. - (next - x);
            if size < span {
                span = size;
                center = x - size / 2.;
            }
        }
        let mut ys = points
            .iter()
            .filter_map(|p| p.lat)
            .map(mercator)
            .collect::<Vec<_>>();
        ys.sort_by(f64::total_cmp);
        let (a, b) = (
            ys.first().copied().unwrap_or(-75.),
            ys.last().copied().unwrap_or(100.),
        );
        let scale = ((w - 74.) / span.max(0.08)).min((h - 84.) / (b - a).max(0.08));
        Self {
            center,
            mid_y: (a + b) * 0.5,
            scale,
            w,
            h,
        }
    }
    pub fn wrap(&self) -> i32 {
        (360. * self.scale).round() as i32
    }
    pub fn pixel(&self, lon: f64, lat: f64) -> (i32, i32) {
        let diff = (lon - self.center + 180.).rem_euclid(360.) - 180.;
        (
            (self.w / 2. + diff * self.scale).round() as i32,
            (self.h / 2. + (self.mid_y - mercator(lat)) * self.scale).round() as i32,
        )
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn no_fallback_to_city_or_private_columns() {
        let mut map = Atlas::default();
        map.import("Type;Id;Nom;Latitude;Longitude;Contact\r\nVille;1;Paris;48,85;2,35;privé\r\nSite;2;Bureau;;;inconnu").unwrap();
        assert_eq!(map.places[1].lat, None);
        assert!(map.route("city:1,site:2").is_err());
        assert!(!serde_json::to_string(&map).unwrap().contains("privé"));
        assert!(
            map.import("Type;Id;Nom;Latitude;Longitude\nSite;1;Erreur;NaN;5")
                .is_err()
        );
        assert_eq!(map.places.len(), 2)
    }
    #[test]
    fn locations_only_use_an_explicit_unambiguous_column() {
        let mut map = Atlas::default();
        map.import("Type;Id;Nom;Latitude;Longitude;Contact\nSite;1;Île;49;'-2.1;secret\nVille;2;Tours;47;1;\nSite;3;Tours;48;2;\nSite;4;Annexe;;;\n").unwrap();
        let headers = ["Titre".into(), "Lieu".into(), "Ville".into()];
        let rows =
            ["Ile", "Tours", "Annexe", ""].map(|v| vec!["Île".into(), v.into(), "Tours".into()]);
        let (points, report) = map.group_page(&headers, &rows, "Lieu").unwrap();
        assert_eq!(points.len(), 1);
        assert!(report.contains("1 ambigus • 1 sans coordonnées • 1 sans correspondance"));
        assert!(!points[0].name.contains("secret"));
        assert!(map.group_page(&headers, &rows, "").is_err());
        assert!(map.group_page(&headers, &rows, "Titre").is_err());
        assert_eq!(map.nearby("site:1;0,2").unwrap().len(), 1);
        assert!(map.nearby("site:4;10").is_err());
        let serialized = serde_json::to_vec(&map.places).unwrap();
        let mut second = Atlas::default();
        assert_eq!(second.import_json(&serialized).unwrap(), 4);
        assert_eq!(second, map);
        assert!(second.import_json(b"[]").is_err());
        assert_eq!(second, map)
    }
    #[test]
    fn projection_and_short_crossing() {
        assert_eq!(mercator(0.), 0.);
        assert!((mercator(90.) - 180.).abs() < 1e-8);
        let mut map = Atlas::default();
        map.enter("a;Île Est;0;179").unwrap();
        map.enter("b;Île Ouest;0;-179").unwrap();
        map.route("a,b").unwrap();
        let v = Viewport::fit(&map.stops(), 500, 350);
        assert!(v.pixel(179., 0.).0 < v.pixel(-179., 0.).0);
        assert!((distance(&map.stops()) - 222.39).abs() < 0.1);
        assert!(map.route("a,a").is_err());
        assert_eq!(map.tour, ["a", "b"])
    }
}
