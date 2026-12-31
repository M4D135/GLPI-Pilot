//! Only this adapter can supply a site, a profile or the local library. A user
//! role is deliberately held back until the private WebView can prove its GLPI
//! identity. The page cannot choose a scope, Windows author or storage path.
use super::*;
use crate::library::Library;
use chrono::Datelike;
const MIXED: &str = "La sélection contient aussi des définitions de l’ancien registre. Oubliez-les séparément avant de tout effacer.";
fn author() -> String {
    std::env::var("USERNAME")
        .unwrap_or_default()
        .chars()
        .filter(|c| !c.is_control())
        .take(80)
        .collect()
}
fn write_export(
    win: &Window,
    web: &Original,
    id: &str,
    bytes: &[u8],
    guard: &dyn Fn() -> Local<()>,
) -> Local<Option<String>> {
    let today = crate::schedule::local_time(now().timestamp()).ok_or(STALE)?;
    let suggested = format!(
        "GLPI-AIPilot-memoire-{:04}{:02}{:02}.txt",
        today.year(),
        today.month(),
        today.day()
    );
    let mut picked = None;
    if !web.confirming(id, || {
        picked = Some(files::dialog(
            win,
            Some("txt"),
            &suggested,
            "Texte (*.txt)\0*.txt\0",
        ));
        picked.as_ref().is_some_and(|r| {
            r.as_ref().is_ok_and(|p| {
                win.confirm(&format!(
                    "Exporter la mémoire privée en clair dans ce nouveau fichier ?\n{}",
                    p.display()
                ))
            })
        })
    }) {
        return Ok(None);
    }
    let path = picked.ok_or(STALE)??;
    let file = path
        .file_name()
        .and_then(|s| s.to_str())
        .filter(|s| !s.contains(':') && s.to_lowercase().ends_with(".txt"))
        .ok_or(STALE)?;
    team::write_checked(&path, bytes, false, guard)?;
    Ok(Some(file.into()))
}
fn old_id(id: &Value) -> bool {
    id.as_str()
        .is_some_and(|s| s.len() == 64 && s.bytes().all(|c| c.is_ascii_hexdigit()))
}
impl Host {
    pub(in crate::ui::original::memory) fn offer_private(
        &mut self,
        web: &Original,
        a: &Value,
        site: &str,
    ) -> Local<Value> {
        let role = self.profile.active();
        if role == Role::User
            || self.check
            || self.demo.is_some()
            || self.archives.busy()
            || self.power.sleeping()
            || policy::blocked()
            || policy::profile() != self.profile
            || self.archives.source.is_none()
            || archives::read(&work::local(false)?)? != self.archives.source
            || web.local_source().is_none()
            || archives::site(&self.settings.value)? != site
        {
            return Err(STALE);
        }
        let author = author();
        let scope = Scope::new(
            role,
            None,
            site,
            &author,
            self.revision,
            policy::generation(),
        )?;
        self.private_memory.offer(&scope, a, site)
    }
    // None delegates an existing site-vocabulary / ticket-rating transaction
    // to its original owner. Neither encryption format is rewritten on a read.
    pub(in crate::ui::original::memory) fn private_memory_call(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Option<Value>> {
        if !op.starts_with("relais.memory.") || self.demo.is_some() || self.check {
            return Ok(None);
        }
        let role = self.profile.active();
        if role == Role::User {
            return match op {
                "relais.memory.list" => Ok(Some(unavailable(OWNER, false))),
                "relais.memory.export" => Err(DENIED),
                "relais.memory.dismiss" => Ok(Some(json!({"dismissed":false}))),
                _ => Err(OWNER),
            };
        }
        if self.archives.source.is_none()
            || self.archives.busy()
            || self.change
            || self.power.sleeping()
        {
            if op == "relais.memory.list" {
                return Ok(Some(unavailable(
                    "La mémoire du poste reste fermée sans source locale active.",
                    false,
                )));
            }
            return Err(PROFILE);
        }
        let old_preview = op == "relais.memory.forget.preview"
            && a["ids"].as_array().is_some_and(|ids| {
                ids.iter()
                    .any(|id| old_id(id) || id.as_str().is_some_and(|s| s.starts_with("avis-")))
            });
        let old_forget = op == "relais.memory.forget"
            && (self
                .memory_review
                .as_ref()
                .is_some_and(|r| a["token"] == r.token)
                || self.feedback.as_ref().is_some_and(|c| c.preview_token(a)));
        if old_preview || old_forget || op == "relais.memory.correct" && old_id(&a["id"]) {
            return Ok(None);
        }
        let root = work::local(false)?;
        let site = archives::site(&self.settings.value)?;
        let profile = self.profile;
        let connection = &self.archives.source;
        let epoch = policy::generation();
        let revision = self.revision;
        let guard = || {
            if policy::blocked()
                || epoch != policy::generation()
                || profile != policy::profile()
                || web.local_source().is_none()
                || &archives::read(&root)? != connection
            {
                return Err(STALE);
            }
            Ok(())
        };
        guard()?;
        let author = author();
        let scope = Scope::new(role, None, &site, &author, revision, epoch)?;
        let reading = Reading {
            root: &root,
            scope: &scope,
            cited: self.feedback.as_ref(),
            guard: &guard,
        };
        let _reservation = if Reading::is_vote(op, a) {
            let Some(lock) = reading.reserve(a)? else {
                return Ok(None);
            };
            Some(lock)
        } else {
            None
        };
        // The historical site register remains readable, editable and exportable.
        // Never claim that two separate files were cleared in a single transaction.
        let old = if matches!(
            op,
            "relais.memory.list" | "relais.memory.export" | "relais.memory.clear.preview"
        ) {
            let home = Site::parse(&site).ok_or(STALE)?;
            Some(workspace::Store::open(&root, home.home(), role)?)
        } else {
            None
        };
        let legacy = old
            .as_ref()
            .map(|db| db.vocabulary(role)?.original_list(role))
            .transpose()?;
        if op == "relais.memory.clear.preview" && legacy.as_ref().is_some_and(|x| x["total"] != 0) {
            let dir = root.join("memoire-relais");
            team::make_local(&dir)?;
            let _lock = team::exclusive(&dir.join("local.lock"))?;
            let active = Book::open(&dir.join(FILE))?;
            self.private_memory.purge();
            if active.items.iter().any(|x| scope.owns(x))
                || self
                    .private_memory
                    .offers
                    .iter()
                    .any(|x| x.scope == scope.stamp())
            {
                return Err(MIXED);
            }
            return Ok(None);
        }
        let hooks = Hooks {
            guard: &guard,
            confirm: &|msg| web.confirming(id, || win.confirm(msg)),
            inspect: &|site, key, texts| {
                reading.inspect((op == "relais.memory.save").then_some(a), site, key, texts)
            },
            export: &|bytes| write_export(win, web, id, bytes, &guard),
            legacy: legacy.as_ref(),
        };
        self.private_memory
            .request(&root, &scope, op, a, &hooks)
            .map(Some)
    }
}
// The same host-only checks protect a new vote and subsequent linked edits.
// Only the fingerprint of the displayed solution may enter the private book.
pub(super) struct Reading<'a> {
    pub(super) root: &'a Path,
    pub(super) scope: &'a Scope<'a>,
    pub(super) cited: Option<&'a Citations>,
    pub(super) guard: &'a dyn Fn() -> Local<()>,
}
impl Reading<'_> {
    pub(super) fn is_vote(op: &str, a: &Value) -> bool {
        op == "relais.memory.feedback" && a["key"].as_str().is_some_and(|s| s.contains(":ticket:"))
    }
    // Keep the site lock through an authorized commit. An already existing
    // opaque rating stays in its own register with its own withdrawal token.
    pub(super) fn reserve(&self, a: &Value) -> Local<Option<workspace::Store>> {
        let scope = self.scope;
        (self.guard)()?;
        if !flag(a, "confirmed", false)? {
            return Err(CONSENT);
        }
        let key = text(a, "key", 3000, "")?;
        if scope.role == Role::User
            || scope.origin(a, key)? != scope.site
            || !valid_key(scope.site, key)
        {
            return Err(MISSING);
        }
        let proof = self.cited.ok_or(MISSING)?;
        let home = Site::parse(scope.site).ok_or(STALE)?;
        let store = workspace::Store::open(self.root, home.home(), scope.role)?;
        let existing =
            proof.legacy_vote(a, scope.role, scope.revision, &store.ratings(scope.role)?)?;
        (self.guard)()?;
        Ok((!existing).then_some(store))
    }
    pub(super) fn inspect(
        &self,
        chosen: Option<&Value>,
        installation: &str,
        ticket: &str,
        sentences: &[&str],
    ) -> Local<String> {
        let Self {
            root,
            scope,
            cited,
            guard,
        } = *self;
        let Scope {
            role,
            revision,
            site,
            ..
        } = *scope;
        if installation != DESK && installation != site {
            return Err(STALE);
        }
        if let Some(c) = cited
            && c.displays(|s| sentences.iter().any(|q| copies(q, s)))
        {
            return Err(COPIED);
        }
        let long = sentences
            .iter()
            .copied()
            .filter(|s| fold(s).split_whitespace().count() >= 5)
            .collect::<Vec<_>>();
        if long.is_empty() && ticket.is_empty() {
            return Ok(String::new());
        }
        guard()?;
        let db = Library::open(root, site, role)?;
        let passage = if !ticket.is_empty() {
            if installation != site || !valid_key(site, ticket) {
                return Err(MISSING);
            }
            let citation = cited.ok_or(MISSING)?;
            if let Some(a) = chosen {
                citation.check_link(a, role, revision)?;
            }
            citation.verify_link(&db, ticket, role, revision)?
        } else {
            String::new()
        };
        // Scope an uncited local note conservatively to the active site's
        // copy checks too. Never search another installation or private cases.
        if !long.is_empty()
            && db.memory_contains(role, guard, |line| long.iter().any(|s| copies(s, line)))?
        {
            return Err(COPIED);
        }
        guard()?;
        Ok(passage)
    }
}
