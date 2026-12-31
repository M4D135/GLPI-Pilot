//! Search and selection retain absolute source coordinates. Expanding a city
//! includes its sites only for the transfer to search, like the native client.
use super::*;

fn place_keys(args: &Value) -> Local<Vec<&str>> {
    let Some(input) = args.get("placeKeys") else {
        return Ok(Vec::new());
    };
    let values = input
        .as_array()
        .filter(|v| v.len() <= 3000)
        .ok_or("La sélection placeKeys accepte au maximum 3000 éléments.")?;
    let mut keys = Vec::new();
    let mut seen = BTreeSet::new();
    for value in values {
        let key = value
            .as_str()
            .filter(|k| !k.trim().is_empty() && k.encode_utf16().count() <= 80)
            .ok_or("Une sélection de la carte est invalide. Rechargez les choix.")?;
        if seen.insert(key) {
            keys.push(key)
        }
    }
    Ok(keys)
}
fn index(ticket: &Value) -> usize {
    ticket["rowIndex"].as_u64().unwrap_or(u64::MAX) as usize
}
fn at(ticket: &Value, place: &str) -> bool {
    place.is_empty() || ticket["placeKey"] == place
}
impl View {
    fn place<'a>(&self, args: &'a Value) -> Local<&'a str> {
        let id = text(args, "placeKey", 80)?;
        if !id.is_empty() && !self.locations.iter().any(|v| v["key"] == id) {
            return Err("Ce lieu n’appartient pas au périmètre de la carte.");
        }
        Ok(id)
    }
    pub(super) fn page(&self, a: &Value) -> Local<Value> {
        let place = self.place(a)?;
        let term = text(a, "search", 300)?.trim();
        let (offset, limit) = page(a)?;
        let found = self
            .tickets
            .iter()
            .filter(|t| {
                at(t, place)
                    && (corrections::contains_ci(s(t, "id"), term)
                        || corrections::contains_ci(s(t, "title"), term))
            })
            .collect::<Vec<_>>();
        let items = found
            .iter()
            .skip(offset)
            .take(limit)
            .map(|t| json!({"ticket":t,"selected":self.selected.contains(&index(t))}))
            .collect::<Vec<_>>();
        Ok(
            json!({"token":self.token,"revision":self.revision,"total":found.len(),"offset":offset,"limit":limit,"selected":self.selected.len(),"items":items}),
        )
    }
    pub(super) fn select(&mut self, a: &Value) -> Local<Value> {
        let mut next = self.selected.clone();
        if flag(a, "clear", false)? {
            next.clear()
        } else {
            let requested = match a.get("rows") {
                None => Vec::new(),
                Some(v) => serde_json::from_value::<Vec<i32>>(v.clone())
                    .ok()
                    .filter(|_| v.to_string().len() <= 100000)
                    .ok_or("Les données du planning sont invalides ou trop volumineuses.")?,
            };
            let keys = place_keys(a)?.into_iter().collect::<BTreeSet<_>>();
            if keys
                .iter()
                .any(|k| !self.locations.iter().any(|v| s(v, "key") == *k))
            {
                return Err("Un lieu sélectionné n’appartient pas à cette carte.");
            }
            let allowed = self.tickets.iter().map(index).collect::<BTreeSet<_>>();
            if requested
                .iter()
                .any(|n| *n < 0 || !allowed.contains(&(*n as usize)))
            {
                return Err("Une ligne sélectionnée est hors du périmètre de cette carte.");
            }
            let rows = if flag(a, "all", false)? {
                allowed
            } else {
                requested
                    .into_iter()
                    .map(|n| n as usize)
                    .chain(
                        self.tickets
                            .iter()
                            .filter(|t| keys.contains(s(t, "placeKey")))
                            .map(index),
                    )
                    .collect()
            };
            if flag(a, "selected", true)? {
                next.extend(rows)
            } else {
                next.retain(|i| !rows.contains(i))
            }
            if next.len() > 2000 {
                return Err(
                    "Une tournée accepte au maximum 2 000 tickets. Réduisez le périmètre ou la sélection ; aucun ticket n’a été ajouté.",
                );
            }
        }
        self.selected = next;
        self.preview = None;
        Ok(json!({"selected":self.selected.len(),"rows":self.selected}))
    }
    pub(super) fn search(&self, a: &Value, cities: &Value) -> Local<Value> {
        let keys = place_keys(a)?;
        let mut expanded = BTreeSet::new();
        let mut places = Vec::new();
        for key in &keys {
            let city = key.strip_prefix("city:").and_then(|id| {
                rows(cities, "cities")
                    .ok()?
                    .iter()
                    .find(|city| city["id"] == id)
            });
            let sites = if let Some(city) = city {
                rows(cities, "sites")?
                    .iter()
                    .filter(|site| site["cityId"] == city["id"])
                    .map(|site| s(site, "id"))
                    .collect::<BTreeSet<_>>()
            } else {
                BTreeSet::new()
            };
            let mut found = false;
            let mut label = city.map(|c| s(c, "name"));
            for location in &self.locations {
                let id = s(location, "key");
                if id == *key || id.strip_prefix("site:").is_some_and(|k| sites.contains(k)) {
                    found = true;
                    expanded.insert(id);
                    label.get_or_insert(s(&location["place"], "label"));
                }
            }
            if !found {
                return Err("Un lieu sélectionné n’appartient plus à cette carte. Actualisez-la.");
            }
            places.push(json!({"key":key,"label":label}));
        }
        let base = self.tickets.iter().map(index).collect::<Vec<_>>();
        let indices = self
            .tickets
            .iter()
            .filter(|t| keys.is_empty() || expanded.contains(s(t, "placeKey")))
            .map(index)
            .collect::<Vec<_>>();
        let mut focus = None;
        if let Some(value) = a.get("rowIndex") {
            let n = value
                .as_i64()
                .and_then(|n| i32::try_from(n).ok())
                .ok_or("La ligne du ticket est invalide.")?;
            focus = self.tickets.iter().find(|t| index(t) == n as usize);
        }
        Ok(
            json!({"revision":self.revision,"indices":indices,"total":indices.len(),"baseIndices":base,"places":places,
            "focusedRow":focus.map(index),"focusedPlaceKey":focus.map(|v|s(v,"placeKey"))}),
        )
    }
    pub(super) fn copy_ids(
        &self,
        a: &Value,
        copy: impl FnOnce(String) -> Local<()>,
    ) -> Local<Value> {
        let place = self.place(a)?;
        let matching = self
            .tickets
            .iter()
            .filter(|t| at(t, place))
            .collect::<Vec<_>>();
        let ids = matching
            .iter()
            .map(|t| s(t, "id"))
            .filter(|v| !v.is_empty())
            .collect::<Vec<_>>();
        if ids.is_empty() {
            return Err("Aucun identifiant exploitable à copier dans ce périmètre.");
        }
        copy(ids.join("\r\n"))?;
        Ok(json!({"copied":ids.len(),"missing":matching.len()-ids.len(),"total":matching.len()}))
    }
}
