//! Manual location layers for the four fictional sites. Never rewrite a source cell.
mod cartes;
pub(in crate::ui::original) use cartes::OPS as MAP_OPS;
pub(in crate::ui::original) mod reference;
pub(in crate::ui::original) mod tours;
use super::{BAD, Demo, Local, Value, classify, json, library::field, team};
use crate::atlas::{Place, distance};
use std::collections::{BTreeMap, BTreeSet};
use std::time::{Duration, Instant};
pub(in super::super) const OPS: &[&str] = &[
    "terrain.correction.prepare",
    "terrain.correction.sites",
    "terrain.correction.apply",
    "terrain.review.correct",
];
const STALE: &str = "Le relevé, le référentiel ou les corrections ont changé. Rouvrez la sélection avant de poursuivre.";
const SELECTION: &str = "Choisissez de 1 à 2 000 tickets distincts du relevé.";
const MOTIVE: &str = "Indiquez un motif lisible pour la correction (1 000 caractères au maximum).";
const LABELS: [&str; 4] = ["A", "B", "C", "D"];
#[derive(Clone, Copy, PartialEq, Eq)]
pub(in crate::ui::original) struct Location {
    index: usize,
    city_only: bool,
}
impl Location {
    fn site(i: usize) -> Self {
        Self {
            index: i,
            city_only: false,
        }
    }
    fn city_id(self) -> String {
        format!("{:032x}", self.index + 1)
    }
    fn site_id(self) -> String {
        format!("{:032x}", self.index + 11)
    }
    fn city(self) -> String {
        format!("Ville exemple {}", LABELS[self.index])
    }
    fn name(self) -> String {
        if self.city_only {
            String::new()
        } else {
            format!("Site exemple {}", LABELS[self.index])
        }
    }
    fn label(self) -> String {
        if self.city_only {
            self.city()
        } else {
            self.name()
        }
    }
    fn point(self) -> Place {
        let x = self.index as f64;
        Place {
            id: self.city_id(),
            name: self.city(),
            lat: Some(44. + x * 0.08),
            lon: Some(5. + x * 0.06),
        }
    }
}
fn sites() -> impl Iterator<Item = Location> {
    (0..LABELS.len()).map(Location::site)
}
type Changes = BTreeMap<String, (Location, String)>;
struct Selection {
    token: String,
    revision: u64,
    started: Instant,
    ids: Vec<(usize, String)>,
    fingerprint: String,
}
#[derive(Default)]
pub(super) struct Terrain {
    reference: reference::Reference,
    detected: BTreeMap<String, Location>,
    corrected_at: BTreeMap<String, String>,
    cartes: cartes::Cartes,
    tours: tours::Registry,
    changes: Changes,
    selection: Option<Selection>,
}
impl Terrain {
    pub(super) fn selection_reset(&mut self) {
        self.selection = None
    }
    fn at(&self, r: &[String]) -> Local<(Location, bool)> {
        if let Some((loc, _)) = self.changes.get(&r[0]) {
            return Ok((*loc, true));
        }
        if let Some(loc) = self.detected.get(&r[0]) {
            return Ok((*loc, false));
        }
        sites()
            .find(|l| l.name() == r[19])
            .map(|l| (l, false))
            .ok_or(BAD)
    }
    pub(super) fn label(&self, r: &[String]) -> Local<String> {
        Ok(self.at(r)?.0.label())
    }
    pub(super) fn cell(&self, r: &[String]) -> Local<Value> {
        let (l, manual) = self.at(r)?;
        Ok(json!({"label":l.label(),"isOverride":manual}))
    }
    fn indicators(&self, d: &Demo) -> Local<Value> {
        let mut places = BTreeMap::new();
        for r in d.table.rows() {
            if classify(r, d.opened)?[0] {
                let l = self.at(r)?.0;
                places.entry(l.index).or_insert_with(|| l.point());
            }
        }
        let points = places.into_values().collect::<Vec<_>>();
        Ok(
            json!({"visits":points.len(),"missing":0,"ambiguous":0,"km":if points.len()<2{None}else{Some(distance(&points))}}),
        )
    }
    fn catalogue(a: &Value) -> Local<Value> {
        let search = field(a, "search", 120)?.trim().to_uppercase();
        let number = |k: &str, default: usize, max: usize| {
            a.get(k).map_or(Ok(default), |v| {
                v.as_u64()
                    .filter(|n| *n <= max as u64)
                    .map(|n| n as usize)
                    .ok_or(BAD)
            })
        };
        let offset = number("offset", 0, 1000000)?;
        let limit = number("limit", 50, 200)?;
        if limit == 0 {
            return Err(BAD);
        }
        let found = sites()
            .filter(|l| {
                l.city().to_uppercase().contains(&search)
                    || l.name().to_uppercase().contains(&search)
            })
            .collect::<Vec<_>>();
        let items=found.iter().skip(offset).take(limit).map(|l|json!({"value":l.site_id(),"label":l.name(),"detail":format!("{} · Adresse fictive de démonstration · {}",l.city(),l.site_id())})).collect::<Vec<_>>();
        Ok(json!({"total":found.len(),"offset":offset,"limit":limit,"items":items}))
    }
}
impl Demo {
    fn location_stamp(&self) -> Local<String> {
        // The exercise catalogue and interpretation are immutable. Recheck source order
        // and all current overrides even if the caller did not change revision.
        let mut state = Vec::new();
        for r in self.table.rows() {
            state.push((
                &r[0],
                &r[1],
                &r[19],
                self.terrain
                    .changes
                    .get(&r[0])
                    .map(|(loc, why)| (loc.index, loc.city_only, why)),
            ))
        }
        Ok(crate::document::hash(
            serde_json::to_vec(&state).map_err(|_| BAD)?,
        ))
    }
    fn prepare_locations(&mut self, rows: &[Value], revision: u64) -> Local<Value> {
        if !(1..=2000).contains(&rows.len()) {
            return Err(SELECTION);
        }
        let mut ids = vec![];
        let mut selected = BTreeSet::new();
        let mut items = vec![];
        let mut can_remove = false;
        for v in rows {
            let i = v
                .as_u64()
                .filter(|i| *i < self.table.rows().len() as u64)
                .ok_or(SELECTION)? as usize;
            if !selected.insert(i) {
                return Err(SELECTION);
            }
            let r = &self.table.rows()[i];
            if r[0].is_empty()
                || self
                    .table
                    .rows()
                    .iter()
                    .filter(|row| row[0] == r[0])
                    .count()
                    != 1
            {
                return Err(
                    "Chaque correction exige une source identifiable et un identifiant de ticket unique dans tout le relevé. Aucun ticket n’a été modifié.",
                );
            }
            let (l, manual) = self.terrain.at(r)?;
            can_remove |= manual;
            ids.push((i, r[0].clone()));
            items.push(json!({"rowIndex":i,"id":r[0],"title":r[1],"siteName":l.name(),"cityName":l.city(),"isOverride":manual}));
        }
        let token = team::guid()?;
        self.terrain.selection = Some(Selection {
            revision,
            token: token.clone(),
            ids,
            started: Instant::now(),
            fingerprint: self.location_stamp()?,
        });
        Ok(
            json!({"token":token,"revision":revision,"count":items.len(),"canRemove":can_remove,"readOnlyReason":"","items":items}),
        )
    }
    pub(super) fn correct(&mut self, op: &str, a: &Value, revision: u64) -> Local<Value> {
        let direct = op == "terrain.review.correct";
        let token = if direct || op == "terrain.correction.prepare" {
            if a["revision"] != revision {
                return Err(STALE);
            }
            if !direct {
                return self.prepare_locations(a["rows"].as_array().ok_or(SELECTION)?, revision);
            }
            self.prepare_locations(std::slice::from_ref(&a["row"]), revision)?["token"]
                .as_str()
                .ok_or(BAD)?
                .to_owned()
        } else {
            field(a, "token", 40)?.into()
        };
        let draft = self.terrain.selection.as_ref().ok_or(STALE)?;
        if draft.token != token
            || draft.revision != revision
            || draft.started.elapsed() >= Duration::from_secs(1200)
            || draft.fingerprint != self.location_stamp()?
        {
            return Err(STALE);
        }
        if op == "terrain.correction.sites" {
            return Terrain::catalogue(a);
        }
        let site = field(a, "siteId", 40)?;
        let city = field(a, "cityId", 40)?;
        let reason = field(a, "reason", 1000)?.trim();
        let flag = |k: &str| a.get(k).map_or(Ok(false), |v| v.as_bool().ok_or(BAD));
        let remove = if direct {
            site.is_empty() && city.is_empty()
        } else {
            flag("remove")?
        };
        let mut next = Terrain {
            changes: self.terrain.changes.clone(),
            detected: self.terrain.detected.clone(),
            ..Default::default()
        };
        let mut tickets = vec![];
        for (i, id) in &draft.ids {
            let r = &self.table.rows()[*i];
            if remove {
                next.changes.remove(id);
            } else {
                let l = if direct && site.is_empty() {
                    let index=sites().find(|l|l.city_id()==city).ok_or("La commune choisie n’est pas enregistrée dans le référentiel de travail.")?.index;
                    Location {
                        index,
                        city_only: true,
                    }
                } else {
                    sites().find(|l| l.site_id() == site).ok_or(if direct {
                        "Le site choisi n’est pas enregistré dans le référentiel de travail."
                    } else {
                        "Choisissez un site enregistré dans le référentiel de travail."
                    })?
                };
                if reason.is_empty() || reason.chars().any(char::is_control) {
                    return Err(MOTIVE);
                }
                next.changes.insert(id.clone(), (l, reason.into()));
            }
            tickets.push(
                json!({"id":id,"before":self.terrain.at(r)?.0.name(),"after":next.at(r)?.0.name()}),
            );
        }
        let after = next.indicators(self)?;
        if !direct && flag("preview")? {
            return Ok(
                json!({"before":self.terrain.indicators(self)?,"after":after,"tickets":tickets,"tours":[]}),
            );
        }
        let rev = revision.checked_add(1).ok_or(BAD)?;
        let timestamp =
            chrono::DateTime::<chrono::Utc>::from(std::time::SystemTime::now()).to_rfc3339();
        for (_, id) in &draft.ids {
            if remove {
                self.terrain.corrected_at.remove(id);
            } else {
                self.terrain
                    .corrected_at
                    .insert(id.clone(), timestamp.clone());
            }
        }
        self.terrain.changes = next.changes;
        self.terrain.selection = None;
        Ok(json!({"revision":rev,"count":tickets.len(),"removed":remove}))
    }
}
#[cfg(test)]
mod tests;

// Reference coordinates only. Missing site coordinates never inherit the city centre.
fn reference(demo: bool, s: &Value) -> Value {
    if !demo {
        return s["cities"].clone();
    }
    let cities=sites().map(|l|json!({"id":l.city_id(),"name":l.city(),"latitude":l.point().lat,"longitude":l.point().lon})).collect::<Vec<_>>();
    let items=sites().map(|l|json!({"id":l.site_id(),"name":l.name(),"cityId":l.city_id(),"address":"Adresse fictive de démonstration","latitude":l.point().lat,"longitude":l.point().lon})).collect::<Vec<_>>();
    json!({"cities":cities,"sites":items})
}
pub(in super::super) fn preview(demo: bool, s: &Value, a: &Value) -> Local<Value> {
    let unknown = match a["kind"].as_str() {
        Some("city") => "La commune n’existe plus dans ce référentiel. Actualisez la page.",
        Some("sites") => "Un site sélectionné n’existe plus. Actualisez la liste.",
        _ => "Le site n’existe plus dans ce référentiel. Actualisez la page.",
    };
    if a["referenceDraft"] == true {
        return Err("Enregistrez le référentiel avant d’ouvrir cette carte.");
    }
    let kind = a["kind"].as_str().unwrap_or("site");
    if !matches!(kind, "site" | "city" | "sites") {
        return Err("Carte attendue : site, sites, commune, ordre des communes ou tournée.");
    }
    let data = reference(demo, s);
    let city = kind == "city";
    let key = if city { "city" } else { "site" };
    let norm = |id: &Value| {
        id.as_str()
            .filter(|v| !v.is_empty() && v.len() <= 50)
            .map(|v| {
                v.strip_prefix(if city { "city:" } else { "site:" })
                    .unwrap_or(v)
                    .to_owned()
            })
            .ok_or(unknown)
    };
    let mut ids = if kind == "sites" {
        a.get("ids")
            .map(|list| {
                list.as_array()
                    .filter(|v| v.len() <= 2000)
                    .ok_or("La sélection de sites est invalide ou trop volumineuse.")?
                    .iter()
                    .map(|item| norm(item).map_err(|_| "Un identifiant de site est invalide."))
                    .collect::<Local<BTreeSet<String>>>()
            })
            .transpose()?
    } else {
        Some(BTreeSet::from([norm(&a["id"])?]))
    };
    let all = ids.is_none();
    let mut places = Vec::new();
    let rows = data[if city { "cities" } else { "sites" }]
        .as_array()
        .ok_or(unknown)?;
    for item in rows {
        let id = item["id"].as_str().ok_or(unknown)?;
        if ids.as_mut().is_some_and(|set| !set.remove(id)) {
            continue;
        }
        let (lat, lon, precision) = match (item["latitude"].as_f64(), item["longitude"].as_f64()) {
            (Some(y), Some(x)) if y.abs() <= 90. && x.abs() <= 180. => (
                Some(y),
                Some(x),
                if city {
                    "Repère de commune · pas une adresse de site"
                } else {
                    "Coordonnées du site"
                },
            ),
            _ => (
                None,
                None,
                "Coordonnées manquantes · à compléter dans le référentiel",
            ),
        };
        let locality = if city {
            Some(item)
        } else {
            data["cities"]
                .as_array()
                .and_then(|rows| rows.iter().find(|c| c["id"] == item["cityId"]))
        };
        let address = item["address"]
            .as_str()
            .filter(|v| !city && !v.is_empty())
            .map(str::to_owned)
            .unwrap_or_else(|| {
                locality
                    .map(|c| {
                        format!(
                            "{} {}",
                            c["postalCode"].as_str().unwrap_or(""),
                            c["name"].as_str().unwrap_or("")
                        )
                        .trim()
                        .to_owned()
                    })
                    .unwrap_or_default()
            });
        places.push(json!({"id":format!("{key}:{id}"),"label":item["name"].as_str().ok_or(unknown)?,"address":address,"precision":precision,"latitude":lat,"longitude":lon}));
    }
    if ids.is_some_and(|s| !s.is_empty()) {
        return Err(unknown);
    }
    places.sort_by(|x, y| {
        super::vues::by_text(
            x["label"].as_str().unwrap_or_default(),
            y["label"].as_str().unwrap_or_default(),
        )
    });
    for (i, p) in places.iter_mut().enumerate() {
        p["sequence"] = json!(i + 1)
    }
    let title = if kind != "sites" {
        places.first().ok_or(unknown)?["label"]
            .as_str()
            .ok_or(unknown)?
    } else if all {
        "Tous les sites"
    } else {
        "Sites sélectionnés"
    };
    Ok(
        json!({"title":title,"routes":[{"id":"route-1","title":title,"ordered":false,"places":places}],"notes":[],"simulation":demo,"notice":"Les repères et étapes sont consultables hors ligne. Le fond de rues OpenStreetMap utilise Internet, sans clé ni compte."}),
    )
}
#[test]
fn original_preview_without_tickets() {
    let mut r: Value =
        serde_json::from_str(include_str!("../../../../../parity/tiles.json")).unwrap();
    // System.Text.Json emits exact whole coordinates as integers.
    for field in ["cities", "sites"] {
        for place in r[field].as_array_mut().unwrap() {
            for k in ["latitude", "longitude"] {
                place[k] = json!(place[k].as_f64().unwrap());
            }
        }
    }
    let sites = preview(true, &Value::Null, &json!({"kind":"sites"})).unwrap();
    assert_eq!(sites["routes"][0]["places"], r["sites"]);
    for c in r["cities"].as_array().unwrap() {
        assert_eq!(
            &preview(true, &Value::Null, &json!({"kind":"city","id":c["id"]})).unwrap()["routes"]
                [0]["places"][0],
            c
        )
    }
    assert!(
        preview(
            true,
            &Value::Null,
            &json!({"kind":"sites","ids":["inconnu"]})
        )
        .is_err()
    );
    let p=preview(false,&json!({"cities":{"sites":[{"id":"s","name":"Salle","cityId":"c","contact":"X","ticket":"privé"}],"cities":[{"id":"c","name":"Commune","latitude":15,"longitude":8}]}}),&json!({"id":"s"})).unwrap();
    assert!(p["routes"][0]["places"][0]["latitude"].is_null());
    assert!(!p.to_string().contains("privé"));
}
