//! Manual library collection. Only the authenticated grid can start a pass.
//! The reader owns the two all-status indexes and one private tab at a time.
//! No receipt or body can be submitted by the application page.
use super::*;
use crate::{
    document::Doc,
    library::{
        Library,
        capture::{Context, Journal, Lease, Target, update::Index},
    },
    ui::collect::live::original::{capture::IndexRead, ticket::TicketRead},
};
use records_cache::personal::Selection;
use std::collections::VecDeque;
const READER: &str = "glpi-pilot-native-visible-v1";
const DATES: &str = "Aucune date de modification fiable dans l’index actuel. Vérifiez le format et le fuseau dans les réglages de bibliothèque.";
const EMPTY: &str = "Aucune fiche de cette sélection n’est disponible dans l’index GLPI actuel.";

struct Queue {
    selection: Selection,
    scope: String,
    owner: Lease,
    retry: Option<Vec<Target>>,
    seeds: VecDeque<Doc>,
    failed: usize,
}
impl Queue {
    fn begin(j: &Journal<'_>, mut selection: Selection, scope: &str) -> Local<Self> {
        let ctx = Context {
            installation: selection.home.clone(),
            fingerprint: selection.signature(scope),
            reader_signature: READER.into(),
        };
        let retry = if selection.mode == "retry" {
            if j.all_tabs(&selection.parent, &ctx)? {
                return Err("Reprenez les passages tous onglets avec le lecteur d’origine.");
            }
            let targets = j.targets(&selection.parent, &ctx, false)?;
            if targets.is_empty() {
                return Err(EMPTY);
            }
            selection.ids = Some(targets.iter().map(|t| t.ticket_id.clone()).collect());
            Some(targets)
        } else {
            None
        };
        let owner = j.begin(
            &ctx,
            &selection.mode,
            &selection.parent,
            retry.as_deref(),
            false,
        )?;
        Ok(Self {
            selection,
            scope: scope.into(),
            owner,
            retry,
            seeds: VecDeque::new(),
            failed: 0,
        })
    }
    fn install(&mut self, j: &Journal<'_>, docs: Vec<Doc>) -> Local<()> {
        if docs.is_empty() {
            return Err(EMPTY);
        }
        if self.retry.is_none()
            && self
                .selection
                .ids
                .as_ref()
                .is_some_and(|ids| ids.len() != docs.len())
        {
            return Err("La sélection a changé. Prévisualiser de nouveau le périmètre.");
        }
        let label = if self.selection.ids.is_some() {
            "Tickets sélectionnés"
        } else {
            "Tous les statuts"
        };
        j.index(
            &self.owner,
            Index {
                installation: &self.selection.home,
                scope: &self.scope,
                label,
                all_statuses: true,
                seeds: &docs,
                limitations: &[],
                selection: self.retry.as_deref(),
            },
        )?;
        if !docs.iter().any(Doc::capture_dated) {
            return Err(DATES);
        }
        self.seeds = docs.into();
        Ok(())
    }
    fn decide(&mut self, j: &Journal<'_>) -> Local<Option<i64>> {
        let seed = self.seeds.front().ok_or(LOST)?;
        if self.selection.mode == "incremental" && j.reusable(seed)? {
            j.reuse(&self.owner, seed)?;
            self.seeds.pop_front();
            return Ok(None);
        }
        let revision = j.observe(&self.owner, seed)?;
        j.reading(&self.owner, &seed.key)?;
        Ok(Some(revision))
    }
    fn save(&mut self, j: &Journal<'_>, revision: i64, read: Local<Value>) -> Local<()> {
        let seed = self.seeds.pop_front().ok_or(LOST)?;
        match read.and_then(|v| seed.attach_read(v)) {
            Ok(body) => {
                j.save(&self.owner, &seed, &body, revision)?;
                self.failed = 0;
            }
            Err(e) => {
                let reason = if e == crate::document::BAD {
                    "invalid-content"
                } else if e == crate::workspace::operations::TIMEOUT {
                    "read-timeout"
                } else {
                    "browser-unavailable"
                };
                j.failure(&self.owner, &seed.key, reason)?;
                self.failed += 1;
                if self.failed >= 3 {
                    return Err(
                        "Trois lectures consécutives ont échoué. Vérifiez la session GLPI avant la reprise.",
                    );
                }
            }
        }
        Ok(())
    }
    fn finish(&self, j: &Journal<'_>, current: Vec<Doc>) -> Local<Value> {
        if !self.seeds.is_empty() {
            return Err(LOST);
        }
        for seed in &current {
            j.confirm(&self.owner, seed, true)?;
        }
        j.verified(&self.owner, true, true)?;
        j.finish(&self.owner, "completed", &[])?;
        j.report(self.owner.id())
    }
}
enum Stage {
    Index(IndexRead, bool),
    Next,
    Body(TicketRead, i64),
}
pub(super) struct Pass {
    queue: Queue,
    stage: Stage,
    source: Option<Vec<u8>>,
    root: std::path::PathBuf,
    due: Instant,
    db: Library,
}
impl Host {
    pub(in crate::ui::original) fn start_library_read(
        &mut self,
        web: &Original,
        id: &str,
        selection: Selection,
    ) -> Local<Value> {
        let site = self.live_site()?;
        let root = work::local(false)?;
        let _lock = team::exclusive(&root.join("source-bibliotheque.lock"))?;
        let c = self
            .relais_live
            .connection
            .as_mut()
            .filter(|c| {
                c.revision == self.revision
                    && c.request.is_none()
                    && c.browser.site.home() == site.home()
                    && c.ticket_ready()
            })
            .ok_or(LOST)?;
        if selection.home != site.home().trim_end_matches('/')
            || c.ticket.is_some()
            || c.capture.is_some()
        {
            return Err(LOST);
        }
        let scope = c.reader.identity(&c.browser)?;
        let role = self.profile.active();
        let db = Library::open(&root, &selection.home, role)?;
        let guard = || {
            if !c.reader.valid()
                || web.local_source().is_none()
                || archives::read(&root)? != self.archives.source
            {
                return Err(LOST);
            }
            Ok(())
        };
        let index = c.reader.index_read(
            c.browser
                .ticket_view(Parent(c.frame.0))
                .map_err(|_| FAILED)?,
        )?;
        let queue = Queue::begin(&db.journal(role, &guard)?, selection, &scope)?;
        c.inspection = None;
        c.capture = Some(Box::new(Pass {
            queue,
            stage: Stage::Index(index, false),
            source: self.archives.source.clone(),
            root,
            due: Instant::now(),
            db,
        }));
        c.request = Some(id.into());
        c.idle = Instant::now();
        Ok(Value::Null)
    }
}
impl Connection {
    pub(super) fn advance_library(&mut self) -> Local<Option<Value>> {
        let mut pass = self.capture.take().ok_or(LOST)?;
        let result = pass.advance(self);
        self.capture = Some(pass);
        self.idle = Instant::now();
        result
    }
}
impl Pass {
    fn advance(&mut self, c: &Connection) -> Local<Option<Value>> {
        if c.browser.current() != c.active || c.active.is_none() {
            return Err(LOST);
        }
        if Instant::now() < self.due {
            return Ok(None);
        }
        let role = policy::profile().active();
        let root = &self.root;
        let source = &self.source;
        let guard = || {
            if !c.reader.valid()
                || c.active != c.browser.current()
                || archives::read(root)? != *source
            {
                return Err(LOST);
            }
            Ok(())
        };
        let queue = &mut self.queue;
        let checked = || {
            if !c.ticket_ready() || c.reader.identity(&c.browser)? != queue.scope {
                return Err(LOST);
            }
            team::exclusive(&root.join("source-bibliotheque.lock"))
        };
        let child = || c.browser.ticket_view(Parent(c.frame.0)).map_err(|_| FAILED);
        match &mut self.stage {
            Stage::Index(scan, last) => {
                let Some(list) = scan.advance(&c.reader)? else {
                    return Ok(None);
                };
                let _lock = checked()?;
                let j = self.db.journal(role, &guard)?;
                let rows = queue.selection.index(&list, READER)?;
                if *last {
                    return queue.finish(&j, rows).map(Some);
                }
                queue.install(&j, rows)?;
                self.stage = Stage::Next;
            }
            Stage::Next => {
                let _lock = checked()?;
                if queue.seeds.is_empty() {
                    self.stage = Stage::Index(c.reader.index_read(child()?)?, true);
                } else if let Some(rev) = queue.decide(&self.db.journal(role, &guard)?)? {
                    let n = queue
                        .seeds
                        .front()
                        .ok_or(LOST)?
                        .seed
                        .ticket
                        .id
                        .parse()
                        .map_err(|_| LOST)?;
                    self.stage = Stage::Body(c.reader.ticket_read(child()?, n, Value::Null)?, rev);
                }
            }
            Stage::Body(scan, rev) => {
                let Some(result) = scan.advance(&c.reader).transpose() else {
                    return Ok(None);
                };
                let _lock = checked()?;
                if result.is_ok() {
                    scan.checked_view(&c.reader)?;
                }
                queue.save(&self.db.journal(role, &guard)?, *rev, result)?;
                self.stage = Stage::Next;
                self.due = Instant::now() + Duration::from_millis(800);
            }
        }
        Ok(None)
    }
}

pub(super) fn check_on_fixture(
    c: &mut Connection,
    wait: impl FnOnce(&mut Connection) -> Local<Value>,
) -> Local<()> {
    if !c.browser.is_fixture_view() || c.request.is_some() || !c.ticket_ready() {
        return Err(LOST);
    }
    struct Sandbox(std::path::PathBuf);
    impl Drop for Sandbox {
        fn drop(&mut self) {
            fixture::library_pages(false);
            let _ = std::fs::remove_dir_all(&self.0);
        }
    }
    let path = std::env::temp_dir().join(format!("glpi-fixture-{}", team::guid()?));
    std::fs::create_dir(&path).map_err(|_| FAILED)?;
    let dir = Sandbox(path);
    let role = policy::profile().active();
    let selection = Selection::check_on_fixture();
    let scope = c.reader.identity(&c.browser)?;
    let db = Library::open(&dir.0, &selection.home, role)?;
    let queue = Queue::begin(&db.journal(role, &|| Ok(()))?, selection, &scope)?;
    fixture::library_pages(true);
    let index = c.reader.index_read(
        c.browser
            .ticket_view(Parent(c.frame.0))
            .map_err(|_| FAILED)?,
    )?;
    c.capture = Some(Box::new(Pass {
        queue,
        db,
        root: dir.0.clone(),
        source: None,
        due: Instant::now(),
        stage: Stage::Index(index, false),
    }));
    c.request = Some("check-library".into());
    let outcome = wait(c);
    drop(c.capture.take());
    let report = outcome?;
    if report["targeted"] != 1
        || report["read"] != 1
        || report["failed"] != 0
        || report["finalScopeVerified"] != true
        || fixture::posts() != 0
        || !c.ticket_ready()
    {
        return Err("Échec du contrôle de la collecte ciblée.");
    }
    let db = Library::open(&dir.0, fixture::HOME.trim_end_matches('/'), role)?;
    let stored = db.journal(role, &|| Ok(()))?.latest()?;
    if stored["runId"] != report["runId"]
        || db.inventory_copy("42")?.is_some()
        || db.inventory_copy("75")?.is_none()
    {
        return Err("Relecture du journal de la bibliothèque impossible.");
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use glpi_pilot::copies::lists::List;
    struct Temp(std::path::PathBuf);
    impl Drop for Temp {
        fn drop(&mut self) {
            let _ = std::fs::remove_dir_all(&self.0);
        }
    }
    fn index(modified: &str) -> List {
        List::from_snapshot(
            ["ID", "Titre", "Statut", "Dernière modification"]
                .map(String::from)
                .to_vec(),
            vec![
                ["42", "Autre ticket", "Nouveau", modified]
                    .map(String::from)
                    .to_vec(),
                ["75", "Installation", "Résolu", modified]
                    .map(String::from)
                    .to_vec(),
            ],
        )
        .unwrap()
    }
    fn body(id: &str) -> Value {
        json!({"ticket":{"id":id,"url":format!("{}front/ticket.form.php?id={id}",fixture::HOME)},
            "title":"Installation","readAt":team::stamp(),"tabs":[{"key":"a","name":"Ticket","loaded":true}],
            "warnings":[],"observedItems":[],"sections":[{"kind":"table","name":"Suivis","tabKey":"a",
            "data":{"headers":["Description"],"rows":[["Formulaire synthétique"]],"complete":true}}]})
    }
    #[test]
    fn captureledger_verified_native_seeds_and_body_are_both_required() {
        let path = std::env::temp_dir().join(format!("glpi-index-{}", team::guid().unwrap()));
        std::fs::create_dir(&path).unwrap();
        let temp = Temp(path);
        let selection = Selection::check_on_fixture();
        let db = Library::open(&temp.0, &selection.home, Role::Tech).unwrap();
        let j = db.journal(Role::Tech, &|| Ok(())).unwrap();
        let list = index("2026-03-26T14:37:05+01:00");
        let seeds = selection.index(&list, READER).unwrap();
        assert_eq!(seeds.len(), 1);
        assert!(seeds[0].attach_read(body("42")).is_err());
        let mut queue = Queue::begin(&j, selection, "all-statuses").unwrap();
        queue.install(&j, seeds).unwrap();
        let rev = queue.decide(&j).unwrap().unwrap();
        queue.save(&j, rev, Ok(body("75"))).unwrap();
        assert!(!db.inventory_copy("75").unwrap().unwrap().confirmed());
        let last = queue.selection.index(&list, READER).unwrap();
        let result = queue.finish(&j, last).unwrap();
        assert_eq!(result["read"], 1);
        assert_eq!(result["isSuccessful"], true);
        assert!(db.inventory_copy("75").unwrap().unwrap().confirmed());
        assert!(db.inventory_copy("42").unwrap().is_none());
        let mut selection = Selection::check_on_fixture();
        selection.mode = "incremental".into();
        let mut repeat = Queue::begin(&j, selection, "all-statuses").unwrap();
        repeat
            .install(&j, repeat.selection.index(&list, READER).unwrap())
            .unwrap();
        assert_eq!(repeat.decide(&j).unwrap(), None);
        let replacement = index("2026-03-26T14:37:06+01:00");
        let result = repeat
            .finish(&j, repeat.selection.index(&replacement, READER).unwrap())
            .unwrap();
        assert_eq!(result["isSuccessful"], false);
        assert_eq!(result["retryCount"], 1);
        let mut retry = Selection::check_on_fixture();
        retry.mode = "retry".into();
        retry.parent = repeat.owner.id().into();
        let mut retry = Queue::begin(&j, retry, "all-statuses").unwrap();
        let undated = retry.selection.index(&index("inconnue"), READER).unwrap();
        assert_eq!(retry.install(&j, undated), Err(DATES));
        j.finish(&retry.owner, "failed", &[]).unwrap();
        assert!(db.inventory_copy("75").unwrap().unwrap().confirmed());
    }
}
