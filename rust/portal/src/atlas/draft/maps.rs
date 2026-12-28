//! Offline preview. The canvas receives only locations. Clipboard payloads are
//! derived separately and never include a ticket title, address or note.
use super::{Atlas, BTreeMap, BTreeSet, Page, Place, Result, Row, TYPES, key, plain};

const UNKNOWN: &str = "Ce lieu n’appartient pas au périmètre de la carte.";
const EMPTY: &str = "Aucun identifiant exploitable à copier dans ce périmètre.";
const MISSING: &str = "Coordonnées manquantes · à compléter dans le référentiel";
const INVALID: &str = "Vérifiez les identifiants des lieux de la carte.";

pub struct Ids {
    pub text: String,
    pub total: usize,
    pub copied: usize,
}
impl Ids {
    pub fn summary(&self) -> String {
        format!(
            "{} identifiant(s) sur {} tickets • {} sans numéro",
            self.copied,
            self.total,
            self.total - self.copied
        )
    }
}
fn locality(row: &Row) -> String {
    [row[5].as_str(), row[3].as_str()]
        .into_iter()
        .filter(|s| !s.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
}
fn detail(p: &Place, catalog: &BTreeMap<String, &Row>) -> (String, &'static str) {
    let (address, precision) = match catalog.get(&p.id) {
        Some(city) if city[0] == TYPES[0] => (
            locality(city),
            "Repère de commune · pas une adresse de site",
        ),
        Some(site) => {
            let address = if site[9].is_empty() {
                catalog
                    .get(&format!("city:{}", site[2]))
                    .map(|city| locality(city))
                    .unwrap_or_default()
            } else {
                site[9].clone()
            };
            (address, "Coordonnées du site")
        }
        None => (String::new(), "Coordonnées déclarées"),
    };
    (
        address,
        if p.lat.is_none() || p.lon.is_none() {
            MISSING
        } else {
            precision
        },
    )
}
impl Atlas {
    pub fn preview_map(&self, input: &str) -> Result<(Vec<Place>, String, bool)> {
        let catalog = self.catalog.rows();
        let input = input.trim();
        let mut ordered = false;
        let (title, places) = if input == "tournée" {
            ordered = true;
            let stops = self.stops();
            if stops.is_empty() || stops.len() != self.tour.len() {
                return Err("Relisez la tournée enregistrée.");
            }
            ("Tournée locale", stops)
        } else if input == "sites" || input.starts_with("sites;") {
            let mut ids = BTreeSet::new();
            if let Some(keys) = input.strip_prefix("sites;") {
                for (n, item) in keys.split(',').enumerate() {
                    let id = item.trim().strip_prefix("site:").unwrap_or(item.trim());
                    if n >= 2000 || id.is_empty() || id.encode_utf16().count() > 50 {
                        return Err(INVALID);
                    }
                    ids.insert(format!("site:{id}"));
                }
            }
            let any = ids.is_empty();
            let mut items = Vec::new();
            for p in &self.places {
                if catalog.get(&p.id).is_some_and(|r| r[0] == TYPES[1])
                    && (any || ids.remove(&p.id))
                {
                    items.push(p.clone());
                }
            }
            if !ids.is_empty() {
                return Err(INVALID);
            }
            items.sort_by_cached_key(|p| plain(&p.name));
            (
                if any {
                    "Tous les sites"
                } else {
                    "Sites sélectionnés"
                },
                items,
            )
        } else {
            (
                "Repère",
                vec![
                    self.places
                        .iter()
                        .find(|p| p.id == input)
                        .ok_or(INVALID)?
                        .clone(),
                ],
            )
        };
        let count = places.iter().filter(|p| p.lat.is_some()).count();
        let mut report = format!(
            "{title} • {count} sur {} avec coordonnées • carte hors ligne",
            places.len()
        );
        for p in &places {
            let (address, precision) = detail(p, &catalog);
            let line = if address.is_empty() {
                precision.into()
            } else {
                format!("{address} • {precision}")
            };
            report.push_str(&format!("\r\n[{}] {line}", p.id));
        }
        Ok((places, report, ordered))
    }

    pub fn map_ids(&self, page: Page<'_>, input: &str) -> Result<Ids> {
        let fields = page
            .columns
            .iter()
            .enumerate()
            .filter(|(_, name)| matches!(key(name).as_str(), "id" | "numero" | "ticketid"))
            .map(|(i, _)| i)
            .collect::<Vec<_>>();
        let [column] = fields[..] else {
            return Err("Utilisez une seule colonne d’identifiants de tickets.");
        };
        let (scope, source) = input
            .split_once(';')
            .map(|(a, b)| (a.trim(), b.trim()))
            .unwrap_or((input.trim(), ""));
        if scope.is_empty() && !input.trim().is_empty() {
            return Err(UNKNOWN);
        }
        let located = if scope.is_empty() {
            None
        } else {
            Some(self.page_locations(page.columns, page.rows, source)?)
        };
        let mut values = Vec::new();
        let mut total = 0;
        for (i, row) in page.rows.iter().enumerate() {
            if let Some(matches) = &located
                && !matches!(matches[i],crate::atlas::Location::Known(p) if p.id==scope)
            {
                continue;
            }
            total += 1;
            let id = row.get(column).ok_or("Ligne de ticket incomplète.")?.trim();
            if id.is_empty() {
                continue;
            }
            if id.len() > 20
                || !id.bytes().all(|c| c.is_ascii_digit())
                || id.parse::<u64>().unwrap_or_default() == 0
            {
                return Err("Numéro de ticket invalide. Copie annulée.");
            }
            values.push(id)
        }
        if !scope.is_empty() && total == 0 {
            return Err(UNKNOWN);
        }
        if values.is_empty() {
            return Err(EMPTY);
        }
        Ok(Ids {
            text: values.join("\r\n"),
            total,
            copied: values.len(),
        })
    }
}
#[cfg(test)]
mod tests {
    use super::super::{label, position};
    use super::*;
    use serde_json::{Value, json};
    fn sample() -> Value {
        serde_json::from_str(include_str!("../../../../parity/maps.json")).unwrap()
    }
    #[test]
    fn maps_reference_distinguishes_city_address_and_position() {
        let mut atlas = Atlas::default();
        for (kind, id, parent, name, address, lat, lon) in [
            ("Ville", "C", "", "Commune", "", "1", "2"),
            ("Site", "S", "C", "Annexe", "", "", ""),
            ("Site", "Z", "C", "Agence", "3 rue Test", "-90", "180"),
            ("Site", "N", "", "Bureau", "", "", ""),
        ] {
            let mut row = Row::default();
            for (i, v) in [
                (0, kind),
                (1, id),
                (2, parent),
                (3, name),
                (9, address),
                (10, lat),
                (11, lon),
                (19, "Privé"),
            ] {
                row[i] = v.into()
            }
            if id == "C" {
                row[5] = "01000".into()
            }
            assert_eq!(
                label(&row),
                format!("{}:{id}", if kind == "Ville" { "city" } else { "site" })
            );
            atlas.places.push(position(&row).unwrap());
            atlas.catalog.0.push(row);
        }
        let catalog = atlas.catalog.rows();
        for p in sample()["points"].as_array().unwrap() {
            let (items, report, ordered) = atlas.preview_map(p["Id"].as_str().unwrap()).unwrap();
            assert!(!ordered && !report.contains("Privé"));
            let point = &items[0];
            let (address, precision) = detail(point, &catalog);
            assert_eq!(p["Id"], point.id);
            assert_eq!(p["Label"], point.name);
            assert_eq!(p["Address"], address);
            assert_eq!(p["Precision"], precision);
            assert_eq!(p["Latitude"].as_f64(), point.lat);
            assert_eq!(p["Longitude"].as_f64(), point.lon);
        }
        let (sites, _, _) = atlas.preview_map("sites;S,site:Z,S").unwrap();
        assert_eq!(
            sites.iter().map(|p| p.id.as_str()).collect::<Vec<_>>(),
            ["site:Z", "site:S"]
        );
        assert_eq!(atlas.preview_map("sites").unwrap().0.len(), 3);
        for bad in [
            "sites;",
            "sites;S,C",
            "sites;Z,disparu",
            "city:bad",
            "tournée",
        ] {
            assert!(atlas.preview_map(bad).is_err())
        }
    }
    fn strings<const N: usize>(items: [&str; N]) -> Vec<String> {
        items.map(String::from).to_vec()
    }
    #[test]
    fn maps_reference_copy_scope_order_duplicates_and_refusals() {
        let mut atlas = Atlas::default();
        for s in ["PAR;Paris;1;2", "LYO;Lyon;4;5", "NUL;Vide;;"] {
            atlas.enter(s).unwrap()
        }
        let columns = strings(["ID", "Titre", "Lieu"]);
        let rows = [
            ("42", "Paris"),
            ("", "Paris"),
            ("75", "Lyon"),
            ("42", "Paris"),
            ("", "Vide"),
            ("81", ""),
        ]
        .map(|(id, name)| strings([id, "Titre privé", name]));
        for op in sample()["operations"].as_array().unwrap() {
            let scope = op["key"].as_str().unwrap();
            if scope == "CANCEL" {
                assert_eq!(op["failure"], "cancelled");
                assert!(op["text"].is_null());
                continue;
            }
            match atlas.map_ids(
                Page {
                    generation: 10,
                    columns: &columns,
                    rows: &rows,
                },
                scope,
            ) {
                Ok(ids) => {
                    assert_eq!(op["text"], ids.text);
                    assert_eq!(
                        op["result"],
                        json!({"copied":ids.copied,"total":ids.total,"missing":ids.total-ids.copied})
                    );
                    assert!(op["failure"].is_null());
                }
                Err(reason) => {
                    assert_eq!(op["failure"], reason);
                    assert!(op["text"].is_null());
                }
            }
        }
    }
    #[test]
    fn maps_copy_fails_closed_for_ambiguous_columns_places_and_untrusted_cells() {
        let mut atlas = Atlas::default();
        atlas.enter("PAR;Paris;1;2").unwrap();
        atlas.enter("BIS;Paris;3;4").unwrap();
        for (cols, id, scope) in [
            (["ID", "Lieu"], "42", "PAR;Lieu"),
            (["ID", "Numéro"], "42", ""),
            (["ID", "Lieu"], "42\r\n75", ""),
            (["ID", "Lieu"], "42", ";Lieu"),
            (["Titre", "Lieu"], "42", ""),
            (["ID", "Lieu"], "0", ""),
        ] {
            let columns = strings(cols);
            let rows = [strings([id, "Paris"])];
            assert!(
                atlas
                    .map_ids(
                        Page {
                            generation: 10,
                            columns: &columns,
                            rows: &rows
                        },
                        scope
                    )
                    .is_err()
            );
        }
    }
}
