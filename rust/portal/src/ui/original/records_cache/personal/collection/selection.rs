//! Freeze only row identities selected in a native preview. Titles, fields,
//! dates and bodies always come from a fresh read of GLPI.
use super::*;
use crate::document::{Doc, IndexRow};
use glpi_pilot::copies::lists::List;

pub(in crate::ui::original) struct Selection {
    pub home: String,
    pub mode: String,
    pub parent: String,
    pub selected_scope: Value,
    pub list_scope: Option<String>,
    pub inventory: Value,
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
            || a["missingOnly"] == true
            || !matches!(mode, "incremental" | "all" | "retry" | "resume")
            || matches!(mode, "retry" | "resume") == parent.is_empty()
            || a.get("ids").is_some()
        {
            return Err("Choisissez une collecte manuelle ou la reprise d’un passage connu.");
        }
        let (mut selected_scope, mut inventory) = (Value::Null, Value::Null);
        let ids = if matches!(mode, "retry" | "resume") {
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
                selected_scope = pending.scope;
                inventory = pending.inventory;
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
            list_scope: if selected_scope.is_null() {
                None
            } else {
                input.list_scope()
            },
            home: input.home,
            selected_scope,
            inventory,
            mode: mode.into(),
            parent: parent.into(),
            ids,
            zone: ctx.zone.into(),
            order: ctx.order.into(),
            settings: Selection::capture_settings(ctx.work.settings),
        })
    }
}
impl Selection {
    fn capture_settings(settings: &Value) -> Value {
        // Include source identity and all ticket interpretation settings. Never persist raw portal parameters.
        json!({"dashboard":{"columnMappings":settings["dashboard"]["columnMappings"]},"ticketDetails":{"idColumn":settings["ticketDetails"]["idColumn"]},
            "sourceBinding":crate::hash(json!([settings["portalUrl"],settings["activeSourceId"],settings["browserChannel"],settings["ticketDetails"],settings["columnPreparationMode"],settings["autoMode"],settings["maxRows"],settings["maxPages"]]).to_string())})
    }
    pub(in crate::ui::original) fn binding(
        settings: &Value,
        zone: &str,
        order: &str,
        scope: &str,
    ) -> String {
        crate::hash(json!([scope, Self::capture_settings(settings), zone, order]).to_string())
    }
    pub(in super::super) fn current_list(
        ctx: &Context<'_>,
    ) -> Local<crate::library::capture::desktop::InventoryView> {
        Ok(inventory::Input::new(ctx)?.view())
    }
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
            selected_scope: Value::Null,
            list_scope: None,
            inventory: Value::Null,
            ids: Some(BTreeSet::from(["75".into()])),
            zone: "Romance Standard Time".into(),
            order: "DMY".into(),
            settings: json!({"dashboard":{}}),
        }
    }
}

#[test]
fn collectiondesk_resume_bound_to_the_source_mapping_identity_and_scope() {
    let source = json!({"portalUrl":"https://collection.invalid/glpi","activeSourceId":"A","browserChannel":"msedge",
        "autoMode":"native","columnPreparationMode":"all","maxRows":500,"maxPages":7,
        "ticketDetails":{"idColumn":"ID"},"dashboard":{"columnMappings":{"id":"ID","assignee":"Agent"}}});
    let binding = |s: &Value| Selection::binding(s, "Europe/Paris", "DMY", "local-entity");
    let expected = binding(&source);
    let mut capture = Selection::check_on_fixture();
    capture.settings = Selection::capture_settings(&source);
    capture.zone = "Europe/Paris".into();
    assert_eq!(capture.signature("local-entity"), expected);
    assert!(!capture.settings.to_string().contains("collection.invalid"));
    for (field, new) in [
        ("activeSourceId", json!("B")),
        ("portalUrl", json!("https://other.invalid")),
        ("maxPages", json!(6)),
        ("maxRows", json!(1000)),
        ("browserChannel", json!("chrome")),
        ("columnPreparationMode", json!("current")),
        ("autoMode", json!("pagination")),
        ("ticketDetails", json!({"idColumn":"Ticket"})),
        ("dashboard", json!({"columnMappings":{"id":"Clé"}})),
    ] {
        let mut copy = source.clone();
        copy[field] = new;
        assert_ne!(binding(&copy), expected, "{field}");
    }
    assert_ne!(
        Selection::binding(&source, "Europe/Paris", "MDY", "local-entity"),
        expected
    );
    assert_ne!(
        Selection::binding(&source, "UTC", "DMY", "local-entity"),
        expected
    );
    assert_ne!(capture.signature("different-entity"), expected);
    let mut copy = source.clone();
    copy["theme"] = json!("light");
    assert_eq!(binding(&copy), expected);
}
