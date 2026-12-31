//! Build the tour projection from the original cells and the effective
//! directory. Never infer a ticket identity from its row number.
use super::*;
use glpi_pilot::context::technician_display;
pub(super) const MISSING: &str = "Chargez un relevé pour consulter les localisations.";
pub(super) struct Source {
    pub rows: Vec<Value>,
    pub info: Value,
    pub stamp: String,
    pub(super) has_status: bool,
    pub(super) assignee: bool,
    pub(super) applied: bool,
    pub(super) message: String,
}
impl Source {
    pub fn read(ctx: &Context<'_>, key: &str, corrections: &Value) -> Local<Self> {
        let file = ctx.file.ok_or(MISSING)?;
        let headers = native(file)?;
        let cols = file.mapping.indices(headers);
        let places = projection::enrich(file, ctx.effective, key, corrections)?;
        let found: BTreeMap<_, _> = places
            .matches
            .iter()
            .filter_map(|m| Some((m["rowIndex"].as_u64()? as usize, m)))
            .collect();
        let mut rows = Vec::with_capacity(file.table.rows().len());
        for (index, line) in file.table.rows().iter().enumerate() {
            let cell = |k: &str| {
                cols.get(k)
                    .and_then(|i| line.get(*i))
                    .map_or("", String::as_str)
            };
            let place = found.get(&index).copied().unwrap_or(&Value::Null);
            let city = s(place, "cityId");
            let site = s(place, "siteId");
            let place_key = if !site.is_empty() {
                format!("site:{site}")
            } else if !city.is_empty() {
                format!("city:{city}")
            } else {
                String::new()
            };
            let assignees = file
                .mapping
                .names("assignee", cell("assignee"))
                .iter()
                .map(|name| technician_display(name))
                .filter(|n| !n.is_empty())
                .collect::<Vec<_>>();
            let due = file
                .mapping
                .date(cell("due"))
                .map(|d| d.format("%Y-%m-%dT%H:%M:%S").to_string());
            let fingerprint = personal::row_digest(
                &[
                    cell("title"),
                    cell("status"),
                    cell("priority"),
                    cell("due"),
                    cell("assignee"),
                    &place_key,
                ]
                .map(str::to_owned),
            );
            let city_name = match s(place, "cityName") {
                "" if place["state"] == 4 => "Commune non renseignée",
                "" => "À localiser",
                name => name,
            };
            rows.push(json!({"index":index,"id":cell("id"),"title":cell("title"),"status":cell("status"),"code":crate::signals::status(cell("status")),
       "priority":cell("priority"),"due":cell("due"),"dueAt":due,"technician":cell("assignee"),"assignees":assignees,
       "group":cell("group"),"cityState":place["state"].as_u64().unwrap_or(1),"cityId":city,"siteId":site,"city":city_name,"site":s(place,"siteName"),
       "placeKey":place_key,"isOverride":place["isOverride"] == true,"siteState":s(place,"siteState"),"explanation":place["explanation"],"fingerprint":fingerprint}));
        }
        let mut techs = BTreeMap::new();
        for row in &rows {
            for name in row["assignees"]
                .as_array()
                .into_iter()
                .flatten()
                .filter_map(Value::as_str)
            {
                techs.entry(name.to_uppercase()).or_insert(name);
            }
        }
        let complete = file
            .archive
            .as_ref()
            .map_or_else(|| file.browser.is_some(), |a| a["complete"] == true);
        let info = json!({"sourceKey":key,"complete":complete,"technicians":techs.into_iter().map(|(key,name)|json!({"key":key,"name":name})).collect::<Vec<_>>()});
        Ok(Self {
            info,
            rows,
            stamp: file.loaded_at.clone(),
            has_status: cols.contains_key("status"),
            assignee: cols.contains_key("assignee"),
            applied: places.applied,
            message: places.message,
        })
    }
    pub fn basket(&self, state: &Session, rev: u64, a: &Value) -> Local<Value> {
        use corrections::{contains_ci, short};
        let worker = technician_display(text(a, "technician", 400)?).to_uppercase();
        let all = flag(a, "allStatuses", false)?;
        let city = text(a, "cityId", 40)?;
        let search = text(a, "search", 120)?.trim();
        let only = flag(a, "selectedOnly", false)?;
        let (offset, limit) = page(a)?;
        let mut matched = 0;
        let mut known = 0;
        let mut unknown = false;
        let mut total = 0;
        let mut items = Vec::new();
        for (i, row) in self.rows.iter().enumerate() {
            if !worker.is_empty()
                && !rows(row, "assignees")?
                    .iter()
                    .any(|name| name.as_str().is_some_and(|t| t.to_uppercase() == worker))
            {
                continue;
            }
            matched += 1;
            let code = row["code"].as_u64().unwrap_or_default();
            unknown |= code == 0;
            if !all && !(1..=4).contains(&code) {
                continue;
            }
            known += 1;
            let selected = state.basket.contains(&i);
            if (!city.is_empty() && row["cityId"] != city)
                || (only && !selected)
                || !(contains_ci(s(row, "id"), search) || contains_ci(s(row, "title"), search))
            {
                continue;
            }
            total += 1;
            if total <= offset || items.len() >= limit {
                continue;
            }
            items.push(json!({"row":i,"id":short(s(row,"id"),120),"title":short(s(row,"title"),2000),
       "status":short(s(row,"status"),120),"priority":short(s(row,"priority"),120),"due":short(s(row,"due"),120),
       "city":row["city"],"site":row["site"],"selected":selected}));
        }
        let message = if !worker.is_empty() && !self.assignee {
            "La colonne du technicien attribué est absente ou non reconnue. Ajoutez-la au relevé ou choisissez sa correspondance dans Réglages → Dashboard."
        } else if !worker.is_empty() && matched == 0 {
            "Ce technicien n’apparaît pas dans les affectations du relevé. Aucun ticket ne lui est attribué dans ce périmètre."
        } else if !self.applied {
            self.message.as_str()
        } else if !all && !self.has_status {
            "La colonne Statut n’est pas reconnue. Choisissez « Tous les statuts » pour préparer un plan sans filtrage d’état."
        } else if !all && known == 0 && unknown {
            "Aucun actif reconnu dans ce périmètre. Des statuts non classés restent accessibles séparément."
        } else {
            "Les étapes regroupent les villes confirmées du relevé. Un site sans commune reste disponible dans le panier pour créer une étape de tournée. Les affectations multiples restent visibles dans chaque tournée concernée ; les totaux par technicien ne s’additionnent pas."
        };
        Ok(
            json!({"revision":rev,"total":total,"offset":offset,"limit":limit,"message":message,"selected":state.basket.len(),"items":items}),
        )
    }
}
pub(super) fn select(ctx: &Context<'_>, state: &mut Session, a: &Value) -> Local<Value> {
    if flag(a, "clear", false)? {
        state.basket.clear();
    } else {
        let rows = a["rows"]
            .as_array()
            .filter(|_| a["rows"].to_string().len() <= 50000)
            .ok_or("Données absentes ou trop volumineuses : rows")?;
        if rows.len() > 2000 {
            return Err("Le panier accepte au maximum 2 000 tickets.");
        }
        let count = ctx.file.ok_or(MISSING)?.table.rows().len();
        let values = rows
            .iter()
            .map(|v| {
                v.as_u64()
                    .filter(|&n| n < count as u64)
                    .map(|n| n as usize)
                    .ok_or("Une ligne sélectionnée n’appartient pas à ce relevé.")
            })
            .collect::<Local<Vec<_>>>()?;
        if flag(a, "selected", true)? {
            state.basket.extend(values);
        } else {
            for i in values {
                state.basket.remove(&i);
            }
        }
        if state.basket.len() > 2000 {
            return Err(
                "Le panier accepte au maximum 2 000 tickets. Retirez des tickets avant d’en ajouter.",
            );
        }
    }
    Ok(json!({"revision":ctx.revision,"selected":state.basket.len()}))
}
