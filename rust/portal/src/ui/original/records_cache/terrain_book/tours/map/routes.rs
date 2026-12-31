//! Ordered previews read the exact planning draft. They never calculate a
//! road route, move a stop, or substitute a city centre for a site.
use super::*;

fn resolve(cities: &Value, key: &str) -> Local<Value> {
    let message = if key.starts_with("site:") {
        "Le site n’existe plus dans ce référentiel. Actualisez la page."
    } else if key.starts_with("city:") {
        "La commune n’existe plus dans ce référentiel. Actualisez la page."
    } else {
        return Err(
            "Une étape n’a pas de lieu reconnu. Corrigez sa localisation dans le planning.",
        );
    };
    map_place(cities, key)?.ok_or(message)
}

fn point(v: &Value, id: &str, label: &str) -> Option<Value> {
    let name = s(v, "label");
    if name.trim().is_empty() && v["latitude"].is_null() && v["longitude"].is_null() {
        return None;
    }
    let valid = v["latitude"].as_f64().is_some_and(|x| x.abs() <= 90.)
        && v["longitude"].as_f64().is_some_and(|x| x.abs() <= 180.);
    Some(
        json!({"id":id,"label":if name.is_empty(){label}else{name},"address":name,
        "precision":if valid{"Coordonnées déclarées"}else{"Coordonnées manquantes · à compléter dans le référentiel"},
        "latitude":valid.then_some(&v["latitude"]),"longitude":valid.then_some(&v["longitude"])}),
    )
}
fn add(routes: &mut Vec<Value>, title: &str, mut places: Vec<Value>) {
    for (i, p) in places.iter_mut().enumerate() {
        p["sequence"] = json!(i + 1)
    }
    routes.push(json!({"id":format!("route-{}",routes.len()+1),"title":title,"ordered":true,"places":places}))
}
fn planned(tour: &Value, cities: &Value) -> Local<Vec<Value>> {
    let mut groups = Vec::<((&str, &str), Vec<&Value>)>::new();
    for stop in rows(tour, "stops")? {
        let field = |k| {
            if s(stop, k).is_empty() {
                s(tour, k)
            } else {
                s(stop, k)
            }
        };
        let key = (field("date"), field("technicianKey"));
        if let Some((_, group)) = groups.iter_mut().find(|(k, _)| *k == key) {
            group.push(stop);
        } else {
            groups.push((key, vec![stop]))
        }
    }
    let mut routes = Vec::new();
    let single = groups.len() == 1;
    for (i, ((day, _), stops)) in groups.into_iter().enumerate() {
        let mut places = Vec::new();
        places.extend(point(&tour["start"], "start", "Départ"));
        for stop in stops {
            places.push(resolve(cities, &schedule::place_key_of_stop(stop))?)
        }
        places.extend(point(&tour["end"], "end", "Retour"));
        let title = if single {
            format!("Tournée · {day}")
        } else {
            format!("Parcours {} · {day}", i + 1)
        };
        add(&mut routes, &title, places);
    }
    if routes.is_empty() {
        add(&mut routes, "Tournée sans étape", Vec::new())
    }
    Ok(routes)
}
impl Book {
    pub(super) fn preview_routes(
        &mut self,
        ctx: &Context<'_>,
        access: Access<'_>,
        a: &Value,
        guard: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        let reference = if flag(a, "referenceDraft", false)? {
            self.load(ctx.saved)?;
            self.check(a)?;
            &self.draft
        } else {
            ctx.effective
        };
        let (routes, note) = match s(a, "kind") {
            "projection" => {
                revision(ctx, a)?;
                let places = self
                    .tours
                    .grouping
                    .cities(ctx.revision)?
                    .into_iter()
                    .map(|city| resolve(reference, &format!("city:{city}")))
                    .collect::<Local<Vec<_>>>()?;
                let mut routes = Vec::new();
                add(&mut routes, "Ordre des communes", places);
                (
                    routes,
                    "Les repères correspondent aux communes, pas aux adresses des sites.",
                )
            }
            "tour" => {
                let session = &mut self.tours.session;
                journal::transact(access.root, &mut self.tours.exercise, guard, |db| {
                    db.restore(session)?;
                    Ok(((), false))
                })?;
                revision(ctx, a)?;
                let tour = session.checked(a)?;
                if !access.source.is_empty() && tour["sourceKey"] != access.source {
                    return Err(UPDATED);
                }
                (
                    planned(&tour, reference)?,
                    "Chaque journée et affectation garde son propre parcours et l’ordre prévu des visites.",
                )
            }
            _ => {
                let mut args = a.clone();
                args["referenceDraft"] = json!(false);
                return demo::terrain::preview(false, &json!({"cities":reference}), &args);
            }
        };
        let title = if routes.len() == 1 {
            s(&routes[0], "title")
        } else {
            "Carte des tournées"
        };
        Ok(json!({"title":title,"routes":routes,"notes":[note,
            "Les pointillés indiquent l’ordre des visites à vol d’oiseau, pas un trajet routier. Les durées du planning restent inchangées."],
            "simulation":false,"notice":"Les repères et étapes sont consultables hors ligne. Le fond de rues OpenStreetMap utilise Internet, sans clé ni compte."}))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn separates_day_and_technician_preserving_stop_order_and_endpoint_precision() {
        let cities = json!({"cities":[{"id":"a","name":"Centre","latitude":48,"longitude":2}],"sites":[{"id":"b","cityId":"a","name":"Atelier"}]});
        let mut tour = json!({"date":"2026-03-26","technicianKey":"tech","start":{"label":"Accueil"},"end":{"latitude":44.2,"longitude":1.0},
            "stops":[{"cityId":"a"},{"siteId":"b","date":"2026-03-27"},{"siteId":"b"},{"cityId":"a","technicianKey":"autre"}]});
        let result = planned(&tour, &cities).unwrap();
        assert_eq!(result.len(), 3);
        assert_eq!(result[0]["places"][1]["id"], "city:a");
        assert_eq!(result[0]["places"][2]["id"], "site:b");
        assert!(result[0]["places"][2]["latitude"].is_null());
        assert_eq!(result[0]["places"][3]["sequence"], 4);
        assert_eq!(result[0]["places"][3]["label"], "Retour");
        assert_eq!(result[1]["title"], "Parcours 2 · 2026-03-27");
        tour["stops"][2]["siteId"] = json!("absent");
        assert!(planned(&tour, &cities).is_err());
    }
}
