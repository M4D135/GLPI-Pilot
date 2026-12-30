//! The current GLPI search is distinct from Relais' all-status crawl. The
//! button belongs to the native frame, never to the remote web document.
use super::*;
use crate::{
    read::{self, Scan},
    site::Page,
};
use base64::{Engine, engine::general_purpose::STANDARD};
use glpi_pilot::{copies::lists::List, ticket::normalize_id};
use records_cache::divergences::Report;

const INCOMPLETE: &str = "Impossible de confirmer tous les tickets de cette recherche. Affichez la liste complète ou un lien CSV toutes pages puis réessayez.";
const CHANGED: &str =
    "La recherche affichée a changé pendant la lecture. Aucune liste n’a été importée.";
const BAD_CSV: &str = "L’export CSV direct de GLPI est inaccessible, ambigu ou dépasse 1 Mio.";
type Mapping = demo::correspondance::State;

fn page(b: &Browser) -> Local<(List, usize, bool)> {
    let v = b
        .read_objects(read::script(&b.site, Page::List).ok_or(LOST)?)
        .ok_or(LOST)?;
    let Scan::Page {
        view,
        total: Some(total),
        more,
        limited: false,
        ..
    } = read::scan(&b.site, Page::List, &v.to_string())?
    else {
        return Err(INCOMPLETE);
    };
    let table = view.table.ok_or(INCOMPLETE)?;
    if total == 0 || table.rows.is_empty() || table.rows.len() > total {
        return Err(INCOMPLETE);
    }
    Ok((List::from_snapshot(table.columns, table.rows)?, total, more))
}

fn csv(b: &Browser) -> Local<Option<List>> {
    let script =
        include_str!("displayed.js").replace("__HOME__", &json!(b.site.home()).to_string());
    let v = b.read_objects(script).ok_or(BAD_CSV)?;
    if v == json!({"absent":true}) {
        return Ok(None);
    }
    let bytes = STANDARD
        .decode(v["csv"].as_str().ok_or(BAD_CSV)?)
        .map_err(|_| BAD_CSV)?;
    if bytes.is_empty() || bytes.len() > 1 << 20 {
        return Err(BAD_CSV);
    }
    let (list, _) = crate::ui::lists::decode(&bytes)?;
    Ok(Some(list))
}

fn identities(list: &List, mapping: &Mapping) -> Local<BTreeSet<String>> {
    let id = mapping
        .bindings(&list.headers)
        .into_iter()
        .find(|f| f.key == "id")
        .and_then(|f| f.index)
        .ok_or(INCOMPLETE)?;
    let mut ids = BTreeSet::new();
    for row in list.rows() {
        let key = normalize_id(row.get(id).ok_or(INCOMPLETE)?).ok_or(INCOMPLETE)?;
        if !ids.insert(key) {
            return Err(INCOMPLETE);
        }
    }
    Ok(ids)
}

fn reconcile(
    before: (List, usize, bool),
    after: (List, usize, bool),
    download: Option<List>,
    map: &Mapping,
    run: &str,
    at: &str,
) -> Local<(List, Option<Report>)> {
    let (visible, total, more) = before;
    let (last, count, next) = after;
    if total != count
        || more != next
        || visible.headers != last.headers
        || visible.rows() != last.rows()
    {
        return Err(CHANGED);
    }
    let shown = identities(&visible, map)?;
    if total == 0 || shown.is_empty() || shown.len() > total || more && shown.len() == total {
        return Err(INCOMPLETE);
    }
    let Some(table) = download else {
        if shown.len() != total || more {
            return Err(INCOMPLETE);
        }
        return Ok((visible, None));
    };
    // Do not surface columns the user has not selected (especially secrets).
    if table.headers != visible.headers
        || table.rows().len() != total
        || !shown.is_subset(&identities(&table, map)?)
    {
        return Err(INCOMPLETE);
    }
    let mut report = Report::new(run, at)?;
    report.sample("initial", &visible, &table, map)?;
    report.sample("final", &last, &table, map)?;
    Ok((table, Some(report)))
}

impl Connection {
    pub(super) fn grid_ready(&self) -> bool {
        if self.displayed {
            self.reader.displayed_ready(&self.browser)
        } else {
            self.reader.ready(&self.browser)
        }
    }
    pub(super) fn request_displayed(&mut self) -> Local<()> {
        if self.publishing || !self.reader.valid() {
            return Err(LOST);
        }
        // SAFETY: this STA owns the frame and its child button.
        let button = unsafe {
            CreateWindowExW(
                0,
                w!("BUTTON"),
                w!("Charger cette recherche"),
                WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON as u32,
                4,
                3,
                242,
                34,
                self.frame.0,
                COLLECT_DISPLAYED as HMENU,
                GetModuleHandleW(null()),
                null(),
            )
        };
        if button.is_null() {
            return Err(FAILED);
        }
        self.displayed = true;
        self.publishing = true;
        self.size = (0, 0);
        self.layout()
    }
    pub(super) fn publish_displayed(
        &self,
        state: &mut records_cache::State,
        mapping: &Mapping,
    ) -> Local<usize> {
        let b = &self.browser;
        if !self.reader.displayed_ready(b) {
            return Err(LOST);
        }
        let role = policy::profile().active();
        let run = team::guid()?;
        let at = team::stamp();
        let before = page(b)?;
        let scope = self.reader.displayed_scope(b, before.1)?;
        let download = csv(b)?;
        if !self.reader.displayed_ready(b) {
            return Err(LOST);
        }
        let after = page(b)?;
        let (table, report) = reconcile(before, after, download, mapping, &run, &at)?;
        let rows = table.rows().len();
        if self.reader.displayed_scope(b, rows)? != scope || b.current() != self.active {
            return Err(LOST);
        }
        state.install_displayed(b.site.home(), table, scope, run, report, role)?;
        Ok(rows)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn list(ids: &[&str]) -> List {
        List::from_snapshot(
            vec!["ID".into(), "Titre".into()],
            ids.iter()
                .map(|n| vec![n.to_string(), "Test".into()])
                .collect(),
        )
        .unwrap()
    }
    #[test]
    fn displayed_never_widens_an_incomplete_or_changing_search() {
        let map = Mapping::default();
        let verify = |last: &[&str], total, download| {
            reconcile(
                (list(&["42"]), total, false),
                (list(last), total, false),
                download,
                &map,
                "1234abcd",
                "2026-01-02T00:00:00Z",
            )
        };
        assert!(verify(&["42"], 1, None).unwrap().1.is_none());
        assert!(verify(&["42"], 2, None).is_err());
        assert!(verify(&["75"], 1, Some(list(&["42"]))).is_err());
        assert!(verify(&["42"], 1, Some(list(&["75"]))).is_err());
        assert!(verify(&["42"], 2, Some(list(&["42", "42"]))).is_err());
        let mut hidden = list(&["42"]);
        hidden.headers[1] = "Secret".into();
        assert!(verify(&["42"], 1, Some(hidden)).is_err());
        let (rows, report) = verify(&["42"], 2, Some(list(&["75", "42"]))).unwrap();
        assert_eq!(rows.rows().len(), 2);
        assert_eq!(report.unwrap().summary()["divergenceTotalCount"], 0);
    }
}
