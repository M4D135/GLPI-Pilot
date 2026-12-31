//! Freeze only row identities selected in a native preview. Titles, fields,
//! dates and bodies always come from a fresh read of GLPI.
use super::*;
use crate::document::{Doc, IndexRow};
use glpi_pilot::copies::lists::List;

pub(in crate::ui::original) struct Selection {
    pub home: String,
    pub mode: String,
    pub parent: String,
    pub ids: Option<BTreeSet<String>>,
    zone: String,
    order: String,
    settings: Value,
}

impl Session {
    pub(in super::super) fn take_selection(
        &mut self,
        ctx: &Context<'_>,
        a: &Value,
    ) -> Local<Selection> {
        if ctx.work.role == Role::User || ctx.message() != AVAILABLE {
            return Err(UNSAFE);
        }
        let input = inventory::Input::new(ctx)?;
        let mode = a["mode"].as_str().ok_or(INVALID)?;
        let parent = a["runId"].as_str().unwrap_or_default();
        if a["automatic"] == true
            || a["allTabs"] == true
            || !matches!(mode, "incremental" | "all" | "retry")
            || (mode == "retry") == parent.is_empty()
            || a.get("ids").is_some()
        {
            return Err("Choisissez une collecte manuelle ou la reprise d’un passage connu.");
        }
        let ids = if mode == "retry" {
            if a["scope"]["enabled"] == true {
                return Err(STALE);
            }
            None
        } else {
            let scope = Scope::parse(&a["scope"])?;
            if scope.enabled {
                let p = self.pending.as_ref().ok_or(STALE)?;
                if p.epoch != policy::generation()
                    || p.revision != ctx.work.revision
                    || a["previewToken"] != p.token
                    || p.source != input.fingerprint
                    || p.scope != json!(scope)
                    || p.targets.is_empty()
                {
                    return Err(STALE);
                }
                let pending = self.pending.take().ok_or(STALE)?;
                Some(pending.targets.into_iter().collect())
            } else if a["confirmedGlobal"] == true && self.pending.is_none() {
                None
            } else {
                return Err(
                    "Confirmez le périmètre global ou prévisualisez la sélection à collecter.",
                );
            }
        };
        Ok(Selection {
            home: input.home,
            mode: mode.into(),
            parent: parent.into(),
            ids,
            zone: ctx.zone.into(),
            order: ctx.order.into(),
            settings: json!({"dashboard":{"columnMappings":ctx.work.settings["dashboard"]["columnMappings"]},"ticketDetails":{"idColumn":ctx.work.settings["ticketDetails"]["idColumn"]}}),
        })
    }
}
impl Selection {
    pub(in crate::ui::original) fn signature(&self, scope: &str) -> String {
        crate::hash(json!([scope, self.settings, self.zone, self.order]).to_string())
    }
    pub(in crate::ui::original) fn index(&self, table: &List, signature: &str) -> Local<Vec<Doc>> {
        let mapping = demo::correspondance::State::restored(&self.settings["dashboard"])?;
        let cols = mapping.indices(&table.headers);
        let id_col = queue::identity_column(&table.headers, &self.settings)?;
        if !cols.contains_key("title") || cols.get("id") != Some(&id_col) {
            return Err(INVALID);
        }
        let mut docs = Vec::new();
        let mut nbytes = 0usize;
        let mut seen = BTreeSet::new();
        for row in table.rows() {
            let id = row
                .get(id_col)
                .and_then(|v| glpi_pilot::ticket::normalize_id(v))
                .ok_or(INVALID)?;
            if !seen.insert(id.clone()) {
                return Err(INVALID);
            }
            if self.ids.as_ref().is_some_and(|ids| !ids.contains(&id)) {
                continue;
            }
            let cell = |k: &str| {
                cols.get(k)
                    .and_then(|&i| row.get(i))
                    .map_or("", String::as_str)
            };
            let modified = cell("updated");
            let document = Doc::from_index(
                &self.home,
                signature,
                IndexRow {
                    id: id.parse().map_err(|_| INVALID)?,
                    headers: &table.headers,
                    cells: row,
                    title: cell("title"),
                    status: cell("status"),
                    category: cell("category"),
                    modified,
                    reliable: review::modified(modified, &self.zone, &self.order),
                },
            )?;
            nbytes = nbytes
                .checked_add(document.encode()?.len())
                .ok_or(INVALID)?;
            if nbytes > 64 * 1024 * 1024 {
                return Err("Index trop volumineux. Réduisez le périmètre de collecte.");
            }
            docs.push(document)
        }
        Ok(docs)
    }
}

impl Selection {
    pub(in crate::ui::original) fn check_on_fixture() -> Self {
        Self {
            home: crate::fixture::HOME.trim_end_matches('/').into(),
            mode: "all".into(),
            parent: String::new(),
            ids: Some(BTreeSet::from(["75".into()])),
            zone: "Romance Standard Time".into(),
            order: "DMY".into(),
            settings: json!({"dashboard":{}}),
        }
    }
}
