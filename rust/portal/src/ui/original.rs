//! Serve the original interface from the embedded bundle on its own private controller.
//! The portal and this local message bridge share no controller, profile or document.
use super::*;
use crate::{browser::Original, team};
use glpi_pilot::{
    bridge::{self, Request},
    permissions::{self, Profile},
};
use serde_json::{Value, json};
use std::sync::LazyLock;
pub(super) mod acceleration;
mod admin_backup;
mod archives;
mod arrangement;
mod detached;
mod floating;
/// The independent native WebView2 watch uses the Edge profile.
pub(super) fn check_watch_recovery(home: &str) -> team::Result<()> {
    let settings = json!({"portalUrl":home,"browserChannel":"msedge"});
    if archives::recovery::Limits::read(&settings, &work::local(false)?).pending {
        return Err(archives::recovery::HOLD);
    }
    Ok(())
}
mod assist;
mod catalogue;
pub(crate) use catalogue::{bge, cuda};
mod chat;
mod check;
mod contributions;
mod copies;
mod demo;
mod distribution;
mod documents;
mod drafts;
mod grid;
mod home;
mod jobs;
mod journal;
mod kbza;
mod launch;
mod memory;
mod navigation;
mod opencode;
mod pack;
mod pilot;
mod preferences;
mod quality;
mod records_cache;
pub(super) use records_cache::personal::inspection::check_on_fixture as check_action_inspection;
#[cfg(test)]
mod registration;
pub(super) mod relais_live;
mod routine;
mod startup;
mod updates;
mod weather_sites;
type Local<T> = std::result::Result<T, &'static str>;
pub(super) const TOOLS: usize = 0x1ae0;
const UNAVAILABLE: &str = "Cette fonction n’est pas encore raccordée. Ouvrez les outils Rust dans le menu de la fenêtre (Alt + Espace).";
static OPS: LazyLock<Vec<&str>> = LazyLock::new(|| {
    let mut list = vec![
        "app.bootstrap",
        "app.ready",
        "host.assist",
        "collect.startup",
        "collect.startup.interrupt",
        "app.close",
        "components.list",
        "app.closeReady",
        "app.appearance",
        "host.editor",
        "host.screens",
        "host.screen",
        "app.copy",
        "session.get",
        "profile.select",
        "profile.configure",
        "settings.get",
        "operations.cancel",
        "relais.warm",
        "relais.agent.status",
        "relais.agent.resume",
        "relais.agent.unload",
        "assistant.ask",
        "library.relais.status",
        "operations.list",
    ];
    list.extend_from_slice(&acceleration::OPS);
    list.extend_from_slice(catalogue::OPS);
    list.extend_from_slice(admin_backup::OPS);
    list.extend_from_slice(archives::OPS);
    list.extend_from_slice(documents::OPS);
    list.extend_from_slice(memory::OPS);
    list.extend_from_slice(chat::OPS);
    list.extend_from_slice(&[
        "maps.preview",
        "maps.tiles",
        "relais.kbza.status",
        "relais.generation.status",
    ]);
    list.extend_from_slice(updates::OPS);
    list.push("relais.pilot.navigate");
    list.extend_from_slice(&distribution::OPS);
    list.extend_from_slice(home::OPS);
    list.extend_from_slice(demo::OPS);
    list.extend_from_slice(demo::READER_OPS);
    list.extend_from_slice(demo::FORM_OPS);
    list.extend_from_slice(demo::poste::OPS);
    list.extend_from_slice(demo::historique::OPS);
    list.extend_from_slice(demo::tableaux::OPS);
    list.extend_from_slice(demo::materiel::OPS);
    list.extend_from_slice(demo::requetes::OPS);
    list.extend_from_slice(demo::vues::OPS);
    list.extend_from_slice(demo::apprentissage::OPS);
    list.extend_from_slice(demo::enrichissement::OPS);
    list.extend_from_slice(demo::automate::OPS);
    list.extend_from_slice(demo::objets::OPS);
    list.extend_from_slice(demo::conflits::OPS);
    list.extend_from_slice(demo::correspondance::OPS);
    list.extend_from_slice(demo::echanges::OPS);
    list.extend_from_slice(demo::redaction::OPS);
    list.extend_from_slice(demo::documents::OPS);
    list.extend_from_slice(demo::resolution::OPS);
    list.extend_from_slice(demo::collecteur::OPS);
    list.extend_from_slice(demo::sources::OPS);
    list.extend_from_slice(demo::imports::OPS);
    list.extend_from_slice(demo::demandes::OPS);
    list.extend_from_slice(demo::banc::OPS);
    list.extend_from_slice(journal::OPS);
    list.extend_from_slice(demo::rapports::OPS);
    list.extend_from_slice(copies::OPS);
    list.extend_from_slice(records_cache::OPS);
    list.extend_from_slice(relais_live::OPS);
    list.extend_from_slice(demo::synthese::OPS);
    list.extend_from_slice(demo::PEOPLE_OPS);
    list.extend_from_slice(opencode::OPS);
    list.extend_from_slice(demo::COLLECT_OPS);
    list.extend_from_slice(demo::TERRAIN_OPS);
    list.extend_from_slice(demo::terrain::tours::OPS);
    list.extend_from_slice(demo::terrain::tours::exports::EXPORTS);
    list.extend_from_slice(demo::terrain::reference::OPS);
    list.extend_from_slice(demo::terrain::MAP_OPS);
    list.extend_from_slice(demo::identity::OPS);
    list.extend_from_slice(demo::PLAN_OPS);
    list.extend_from_slice(demo::LIBRARY_OPS);
    list.extend_from_slice(demo::SHARED_OPS);
    list.extend_from_slice(demo::CONFIG_OPS);
    list.extend_from_slice(&[
        "workspace.export",
        "sharing.business.export",
        "sharing.business.resolve",
        "sharing.dataset.load",
    ]);
    list.extend_from_slice(pilot::OPS);
    list.extend_from_slice(weather_sites::OPS);
    list.sort_unstable();
    list.dedup();
    list
});
static KNOWN: LazyLock<Vec<&str>> = LazyLock::new(|| {
    include_str!("../../../parity/operations.txt")
        .lines()
        .collect()
});
// The original 537 names are pinned. Additions are separately enumerated
// and admitted only by the authenticated local Windows renderer.
pub(super) const NATIVE: &[&str] = &[
    "pilot.draft",
    "pilot.calls",
    "pilot.review",
    "pilot.notes",
    "pilot.assistant.open",
    "pilot.console.run",
    "pilot.desktop",
];
static ACCEPTED: LazyLock<Vec<&str>> = LazyLock::new(|| {
    KNOWN
        .iter()
        .copied()
        .chain(NATIVE.iter().copied())
        .collect()
});
struct Host {
    resume: arrangement::Resume,
    floating: std::collections::BTreeMap<&'static str, floating::Floating>,
    preview: Option<detached::Preview>,
    tabs: glpi_pilot::desk::Desk,
    desktop: glpi_pilot::desktop::Desktop,
    settings: preferences::Settings,
    pilot: pilot::Pilot,
    boards: demo::tableaux::State,
    weather_sites: weather_sites::State,
    profile: Profile,
    revision: u64,
    demo: Option<demo::Demo>,
    engine: String,
    check: bool,
    with_model: bool,
    started: bool,
    startup: startup::Offer,
    distribution_draft: Option<distribution::Draft>,
    ready: bool,
    change: bool,
    editing: bool,
    assistant: Assistant,
    agenda_edits: demo::diary::live::schedule::changes::Edits,
    calendar_reviews: demo::diary::live::schedule::changes::clashes::Reviews,
    calendar_reminders: Option<demo::diary::live::schedule::reminders::Queue>,
    power: power::Power,
    fichier: Option<copies::Work>,
    alert_book: records_cache::alerts::Book,
    field_book: records_cache::field_book::Book,
    terrain_book: records_cache::terrain_book::Book,
    population_book: records_cache::population_book::Book,
    personal: records_cache::personal::Session,
    records_cache: records_cache::State,
    suspended: Option<Box<records_cache::State>>,
    relais_live: relais_live::State,
    conversation: Option<(String, Role)>,
    pending: Option<String>,
    picture: Option<chat::Picture>,
    catalogue: catalogue::Manager,
    admin_backup: admin_backup::State,
    archives: archives::Archives,
    guides_state: documents::State,
    memory_review: Option<memory::Review>,
    private_memory: memory::Pending,
    feedback: Option<memory::Citations>,
    proposed: Option<memory::Proposal>,
    jobs: jobs::Desk,
    routine: routine::Desk,
    journal: journal::State,
    update: Option<updates::Selection>,
    shared: Option<Box<updates::shared::Shared>>,
    component: opencode::Install,
    close: bridge::CloseHandshake,
    delay: Option<(String, Instant)>,
}
fn session(profile: Profile, revision: u64) -> Value {
    if profile.active() == Role::User {
        return json!({"profile":profile,"revision":revision,"administration":false,"status":"Assistance informatique","installation":"","account":""});
    }
    let mut result = home::session(revision);
    result["profile"] = json!(profile);
    result["administration"] = json!(profile.active() == Role::Admin);
    result
}
fn bootstrap(profile: Profile, revision: u64, settings: &Value) -> Value {
    let user = profile.active() == Role::User;
    let mut root = json!({"version":env!("CARGO_PKG_VERSION"),"session":session(profile,revision),
        "capabilities":profile.active().visible_operations(&OPS)});
    if user {
        root["settings"] = json!({"theme":settings["theme"],"interfaceZoomPercent":settings["interfaceZoomPercent"]});
    } else {
        root["settings"] = settings.clone();
        root["runtime"] = json!("Rust · WebView2");
        root["operations"] = json!([]);
    }
    root
}
fn reply(web: &Original, id: &str, value: Local<Value>) -> Result<()> {
    use glpi_pilot::console::Status;
    let status = match &value {
        Ok(v) if v.get("cancelled") == Some(&Value::Bool(true)) => Status::Cancelled,
        Ok(_) => Status::Ok,
        Err(e) if *e == glpi_pilot::models::local::CANCELLED => Status::Cancelled,
        Err(e) if *e == PROFILE || *e == UNAVAILABLE || *e == glpi_pilot::console::HELP => {
            Status::Denied
        }
        Err(_) => Status::Error,
    };
    web.end_audit(id, status);
    let answer = value.map_err(|e| {
        if e == glpi_pilot::models::local::CANCELLED {
            bridge::OperationError::Cancelled
        } else {
            bridge::OperationError::Failed(e)
        }
    });
    web.send(&bridge::reply(id, answer))
}
fn event(web: &Original, name: &str, v: Value) -> Result<()> {
    web.send(&bridge::event(name, v).map_err(|_| FAILED)?)
}
impl Host {
    fn new(check: bool) -> Local<Self> {
        let mut settings = preferences::Settings::load(check)?;
        let profile = policy::profile();
        let archives = archives::Archives::load(&mut settings.value, check, profile.active())?;
        routine::hydrate(&mut settings.value, check, profile.active());
        records_cache::interpretation::load_active(&mut settings.value, check, profile.active())?;
        records_cache::people::hydrate(&mut settings.value, check, profile.active())?;
        let mut pilot =
            pilot::Pilot::load(&mut settings.value, check, profile.active()).unwrap_or_default();
        // A refused recovery must not prevent startup. The next backup.list
        // reports the retained refusal instead of retrying at each launch.
        let _ = admin_backup::restore_on_open(
            check,
            profile,
            &archives,
            &mut pilot,
            &mut settings.value,
        );
        Ok(Self {
            engine: String::new(),
            desktop: Default::default(),
            with_model: check
                && std::env::args_os()
                    .nth(1)
                    .is_some_and(|s| s == "--check-gui-ai"),
            distribution_draft: None,
            startup: startup::Offer::new(),
            settings,
            profile,
            pilot,
            boards: Default::default(),
            weather_sites: Default::default(),
            revision: 1,
            demo: None,
            check,
            started: false,
            ready: false,
            editing: false,
            change: false,
            assistant: Default::default(),
            agenda_edits: Default::default(),
            calendar_reviews: Default::default(),
            calendar_reminders: None,
            power: Default::default(),
            fichier: None,
            alert_book: Default::default(),
            field_book: Default::default(),
            terrain_book: Default::default(),
            population_book: Default::default(),
            resume: Default::default(),
            floating: Default::default(),
            preview: None,
            tabs: Default::default(),
            personal: Default::default(),
            records_cache: Default::default(),
            suspended: None,
            relais_live: Default::default(),
            conversation: None,
            pending: None,
            picture: None,
            catalogue: catalogue::Manager::default(),
            admin_backup: Default::default(),
            archives,
            guides_state: Default::default(),
            memory_review: None,
            private_memory: Default::default(),
            feedback: None,
            proposed: None,
            jobs: Default::default(),
            routine: Default::default(),
            journal: Default::default(),
            update: None,
            shared: None,
            component: Default::default(),
            close: Default::default(),
            delay: None,
        })
    }
    fn answer(&self) -> Local<Value> {
        let message = self
            .assistant
            .last_reply()
            .ok_or("Réponse locale indisponible.")?;
        if self.assistant.sensitive() {
            return Ok(
                json!({"view":{"state":"warning","warning":message,"gestures":[],"advice":[],"others":[]}}),
            );
        }
        if self
            .conversation
            .as_ref()
            .is_some_and(|(_, r)| *r == Role::User)
        {
            // The requester renders one action from view.advice. A technical
            // letter is only rendered in the technician's notebook.
            if let Some(step) = self.assistant.instruction() {
                return Ok(
                    json!({"view":{"state":"advice","gestures":[],"advice":[step],"others":[]}}),
                );
            }
            return Ok(json!({"message":message}));
        }
        Ok(
            json!({"talk":"text","message":message,"searchable":false,"mark":"Assistance locale","view":{}}),
        )
    }
    fn ask(&mut self, id: &str, args: &Value) -> Local<Value> {
        let text = args["question"]
            .as_str()
            .map(str::trim)
            .filter(|s| !s.is_empty() && s.encode_utf16().count() <= 4000)
            .ok_or("Saisissez une demande.")?;
        if !self
            .profile
            .active()
            .matches_audience(args["audience"].as_str())
        {
            return Err(PROFILE);
        }
        if args.get("ticket").is_some() || args["search"] == true || args.get("draft").is_some() {
            return Err(UNAVAILABLE);
        }
        let role = if self
            .profile
            .active()
            .published_only(args["mode"].as_str().unwrap_or(""))
        {
            Role::User
        } else {
            self.profile.active()
        };
        let key = args["conversationId"].as_str().unwrap_or("");
        if key.len() > 128 {
            return Err("Identifiant de conversation invalide.");
        }
        let fresh = key.is_empty()
            || self
                .conversation
                .as_ref()
                .is_none_or(|(k, r)| k != key || *r != role);
        if self.pending.is_some() {
            return Err("Une question est déjà en cours.");
        }
        if fresh {
            self.assistant = Assistant::default();
            self.conversation = Some((key.to_owned(), role));
        }
        self.power.request(self.check)?;
        let generate = self.demo.is_none() && self.with_model && crate::assistant::pack().is_ok();
        self.assistant.ask(text, generate, false, role, None)?;
        if self.assistant.busy() {
            self.pending = Some(id.to_owned());
            return Ok(Value::Null);
        }
        self.answer()
    }
    fn current(&self) -> Value {
        let session = session(self.profile, self.revision);
        if let Some(exercise) = &self.demo {
            exercise.describe(session)
        } else if self.profile.active() != Role::User {
            self.records_cache.describe(session)
        } else {
            session
        }
    }
    fn switch_exercise(&mut self, enter: bool) -> Local<Value> {
        if self.relais_live.busy() || self.admin_backup.preparing() || self.archives.busy() {
            return Err(PROFILE);
        }
        if self.profile.active() == Role::User || self.pending.is_some() || self.assistant.busy() {
            return Err(PROFILE);
        }
        if enter && self.journal.active() {
            return Err("Arrêtez l’essai avant de passer en simulation.");
        }
        if enter {
            let previous = self
                .demo
                .as_ref()
                .map_or_else(|| self.settings.value.clone(), |d| d.previous.clone());
            let exercise = demo::Demo::open(previous.clone())?;
            self.settings.value = previous;
            exercise.simulation_settings(&mut self.settings.value);
            self.fichier = None;
            if self.demo.is_none() {
                self.suspended = Some(self.records_cache.suspend());
            }
            self.demo = Some(exercise);
        } else {
            self.settings.value = self
                .demo
                .take()
                .ok_or("Aucune simulation ouverte.")?
                .previous;
        }
        self.archives.after_reset();
        self.picture = None;
        self.relais_live.clear();
        self.guides_state.clear();
        self.feedback = None;
        self.proposed = None;
        self.private_memory = Default::default();
        if !enter {
            self.records_cache = self
                .suspended
                .take()
                .map(|state| *state)
                .unwrap_or_default();
        }
        self.revision += 1;
        self.conversation = None;
        self.assistant = Assistant::default();
        Ok(self.current())
    }
    fn save_document(&mut self, win: &Window, file: demo::documents::File) -> Local<Value> {
        if self.demo.is_none()
            || policy::blocked()
            || policy::profile() != self.profile
            || self.profile.active() == Role::User
        {
            return Err(PROFILE);
        }
        let cancel = || json!({"simulated":true,"cancelled":true,"saved":false,"count":0,"preparedBytes":file.data.len(),"preparedRows":file.count});
        if self.check {
            return Ok(cancel());
        }
        let filter = match file.ext {
            "html" => "HTML\0*.html\0",
            "csv" => "CSV\0*.csv\0",
            "xlsx" => "Excel\0*.xlsx\0",
            "jsonl" => "JSON Lines\0*.jsonl\0",
            "json" => "JSON\0*.json\0",
            _ => return Err(UNAVAILABLE),
        };
        let suggestion = format!("GLPI-{}-simulation.{}", file.name, file.ext);
        let path = match files::dialog(win, Some(file.ext), &suggestion, filter) {
            Ok(p) => p,
            Err("Choix annulé.") => return Ok(cancel()),
            Err(e) => return Err(e),
        };
        let name = path.to_str().ok_or(team::IO)?;
        let target = metrics::file_path(name, file.ext)?;
        if !win.confirm(&format!(
            "Créer un nouveau fichier en clair avec les données de cette simulation ?\n{name}"
        )) {
            return Ok(cancel());
        }
        team::write_checked(target, &file.data, false, || {
            if policy::blocked() || policy::profile() != self.profile {
                Err(PROFILE)
            } else {
                Ok(())
            }
        })?;
        if let Some(token) = file.marker {
            self.demo.as_mut().ok_or(PROFILE)?.materiel(
                "field.printed",
                &json!({"token":token}),
                self.revision,
            )?;
        }
        Ok(
            json!({"simulated":true,"path":name,"cancelled":false,"saved":true,"count":file.count,"rows":file.count,"hierarchy":file.hierarchy,"truncatedCells":0}),
        )
    }
    fn map_access(role: Role) -> Local<()> {
        if role == Role::User {
            Err(records_cache::personal::DENIED)
        } else {
            Ok(())
        }
    }
    fn call(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        args: &Value,
        identity_notice: &mut Option<Value>,
    ) -> Local<Value> {
        if policy::blocked() || self.change || policy::profile() != self.profile {
            return Err(PROFILE);
        }
        if !self.check && matches!(op, "assistant.ask" | "relais.agent.ask" | "relais.warm") {
            return Err("Ouvrez Relais Assistant depuis le bandeau.");
        }
        self.startup_other(web, op)?;
        if self.admin_backup.maintaining()
            && !matches!(op, "operations.cancel" | "app.closeReady" | "app.ready")
        {
            return Err("Maintenance de la bibliothèque en cours.");
        }
        if !self.started && op != "app.bootstrap" {
            return Err("Démarrage incomplet.");
        }
        let role = self.profile.active();
        launch::access(role, op)?;
        jobs::access(role, op)?;
        if op.starts_with("relais.files.") || op.starts_with("relais.documents.") {
            copies::access(role)?;
        }
        if matches!(
            op,
            "dashboard.weatherSelection.save"
                | "dashboard.weatherSelection.remove"
                | "dashboard.business.copy"
                | "dashboard.get"
                | "dashboard.rows"
                | "dashboard.copyIds"
                | "dashboard.data"
                | "dashboard.catalog"
        ) {
            demo::tableaux::check_access(role, op)?;
        }
        let overview = matches!(
            op,
            "workplace.overview" | "workplace.overview.rows" | "workplace.day.outages"
        );
        if overview {
            demo::tableaux::check_access(role, op)?;
        }
        if matches!(
            op,
            "admin.sites.export"
                | "update.sites.preview"
                | "update.sites.page"
                | "update.sites.apply"
        ) {
            weather_sites::access(role, op)?;
        }
        if matches!(op, "maps.preview" | "maps.tiles") || demo::terrain::MAP_OPS.contains(&op) {
            Self::map_access(role)?;
        }
        if (op == "library.tickets.total"
            || op == "workplace.scope"
            || op.starts_with("backup.")
            || records_cache::personal::OPS.contains(&op)
            || records_cache::population_book::OPS.contains(&op)
            || records_cache::terrain_book::OPS.contains(&op)
            || records_cache::alerts::OPS.contains(&op))
            && role == Role::User
        {
            return Err(records_cache::personal::DENIED);
        }
        if op.starts_with("library.index.") || op.starts_with("library.history.") {
            crate::library::index::original_access(role, op, false)?;
        }
        if (records_cache::technicians::OPS.contains(&op)
            || archives::READ.contains(&op)
            || demo::banc::OPS.contains(&op)
            || op == "library.conflicts")
            && role == Role::User
        {
            return Err("Cette opération nécessite le profil Technicien ou Administrateur.");
        }
        if matches!(
            op,
            "identity.get"
                | "identity.set"
                | "identity.create"
                | "calendar.suggest"
                | "calendar.get"
                | "calendar.summary"
                | "calendar.item"
                | "calendar.identity"
                | "calendar.resource.save"
                | "calendar.tickets"
                | "calendar.reminders.check"
        ) || demo::diary::live::schedule::changes::OPS.contains(&op)
            || demo::diary::live::schedule::changes::clashes::OPS.contains(&op)
        {
            demo::diary::live::schedule::slots::access(role)?;
        }
        if opencode::OPS.contains(&op)
            || matches!(op, "relais.graphics.status" | "relais.graphics.use")
        {
            opencode::access(role)?;
        }
        if role == Role::User && op == "relais.memory.export" {
            return Err("Cette opération nécessite le profil Technicien ou Administrateur.");
        }
        if op.starts_with("queries.") {
            demo::tableaux::check_access(role, op)?;
        }
        if role == Role::User && matches!(op, "records.list" | "terrain.correction.prepare") {
            return Err(records_cache::personal::DENIED);
        }
        if role == Role::User
            && !permissions::user_operation(op)
            && !matches!(op, "app.ready" | "app.closeReady" | "host.editor")
        {
            return Err(PROFILE);
        }
        if op.starts_with("admin.") && role != Role::Admin {
            return Err("Cette action nécessite le profil Administrateur.");
        }
        if self.demo.is_none()
            && self.records_cache.restored_file()
            && crate::library::capture::desktop::offline::READ.contains(&op)
        {
            return self.cached_collection(web, op, args);
        }
        if op == "pilot.desktop" {
            if (self.check && !check::tabs_enabled())
                || role == Role::User
                || web.local_source().is_none()
                || args["revision"] != self.revision
            {
                return Err(PROFILE);
            }
            let request = &args["request"];
            if matches!(
                request["op"].as_str(),
                Some("reopen" | "restoreWindows" | "saveWindows" | "endRestore")
            ) {
                return self.window_request(win, web, request);
            }
            if request["op"] == "reset" {
                self.personal.revoke_link();
                web.popups.suspend();
                self.preview = None;
            }
            if matches!(request["op"].as_str(), Some("focus" | "foreground")) {
                let tab = request["tab"].as_str().ok_or(PROFILE)?;
                let frame = self.floating.get(tab).ok_or(PROFILE)?;
                if self.change
                    || self.journal.active()
                    || !self.tabs.retains_window(self.revision, tab)
                    || !frame.valid(self.revision, &self.settings.value)
                {
                    return Err(PROFILE);
                }
                if request["op"] == "focus" {
                    frame.focus();
                }
                return Ok(json!({"focused":frame.foreground()}));
            }
            if request["op"] == "attach" {
                self.preview = None;
                return Ok(json!({"attached":true}));
            }
            if request["op"] == "detach" {
                if self.journal.active() || self.change {
                    return Err(PROFILE);
                }
                let tab = request["tab"].as_str().ok_or(PROFILE)?;
                let lines: Vec<String> =
                    serde_json::from_value(request["lines"].clone()).map_err(|_| PROFILE)?;
                let title = self.tabs.projection(self.revision, tab, &lines)?;
                self.preview = Some(detached::Preview::open(
                    win,
                    self.revision,
                    &self.settings.value,
                    title,
                    tab,
                    &lines,
                )?);
                return Ok(json!({"detached":true}));
            }
            if request["op"] == "close"
                && self
                    .preview
                    .as_ref()
                    .is_some_and(|p| request["tab"] == p.tab)
            {
                self.preview = None
            }

            let mut next = self.tabs.clone();
            let persistent = !self.check && self.demo.is_none() && !self.records_cache.testing();
            if persistent {
                next.restore(self.revision, &self.settings.desktop);
            }
            let mut state = next.execute(self.revision, request.clone())?;
            if persistent
                && matches!(
                    request["op"].as_str(),
                    Some(
                        "visit"
                            | "pin"
                            | "move"
                            | "close"
                            | "configure"
                            | "defaults"
                            | "store"
                            | "load"
                    )
                )
            {
                self.settings.save_desktop(next.preferences(), role)?;
            }
            if matches!(request["op"].as_str(), Some("load" | "defaults")) {
                self.preview = None
            }
            self.tabs = next;
            self.window_plan(win, request, &mut state)?;
            return Ok(state);
        }
        if NATIVE.contains(&op) {
            if role == Role::User || self.demo.is_some() || self.records_cache.testing() {
                return Err(PROFILE);
            }
            self.check_live_grid(web)?;
            return self.private_workplace(win, web, id, op, args);
        }
        if !OPS.contains(&op) {
            return Err(UNAVAILABLE);
        }
        if !matches!(op, "operations.cancel" | "app.closeReady") {
            self.check_live_grid(web)?;
        }
        if self.demo.is_none() && records_cache::population_book::OPS.contains(&op) {
            return self.population_request(win, web, id, op, args);
        }
        if self.demo.is_none() && (demo::materiel::OPS.contains(&op) || op == "field.export") {
            return self.field_request(win, web, id, op, args);
        }
        if self.demo.is_none() && (op == "maps.preview" || demo::terrain::MAP_OPS.contains(&op)) {
            return self.native_map(win, web, op, args);
        }
        if self.demo.is_none() && records_cache::terrain_book::OPS.contains(&op) {
            return self.terrain_reference(win, web, id, op, args);
        }
        if self.demo.is_none() && records_cache::alerts::OPS.contains(&op) {
            return self.alert_request(web, op, args);
        }
        if self.demo.is_none() && records_cache::personal::OPS.contains(&op) {
            return self.private_workplace(win, web, id, op, args);
        }
        self.records_cache.check_operation(op)?;
        if (self.demo.is_some() || self.records_cache.testing())
            && matches!(
                op,
                "relais.agent.unload"
                    | "relais.agent.resume"
                    | "profile.configure"
                    | "profile.select"
                    | "app.copy"
                    | "host.screen"
            )
        {
            return Err("Commande indisponible pendant la démonstration.");
        }
        if op == "relais.pilot.navigate" {
            if role == Role::User || self.demo.is_some() {
                return Err(PROFILE);
            }
            return navigation::propose(args);
        }
        if matches!(op, "maps.preview" | "maps.tiles") {
            if role == Role::User || web.local_source().is_none() {
                return Err(PROFILE);
            }
            web.sync_tiles(
                self.revision,
                role,
                self.demo.is_some() || self.records_cache.testing(),
            );
            if op == "maps.preview" {
                let mut model = if args["referenceDraft"] == true
                    && let Some(d) = self.demo.as_ref()
                {
                    d.reference_map(args, self.revision)?
                } else {
                    demo::terrain::preview(self.demo.is_some(), &self.settings.value, args)?
                };
                model["token"] = json!(web.preview_token()?);
                return Ok(model);
            }
            let token = args["token"].as_str().ok_or(UNAVAILABLE)?;
            let on = args["enabled"].as_bool().ok_or(UNAVAILABLE)?;
            if on {
                web.verify_preview(token)?;
                let epoch = policy::generation();
                if self.check || !web.confirming(id,||win.confirm("Autoriser OpenStreetMap à recevoir les coordonnées des tuiles affichées et votre adresse IP pour cette carte uniquement ? Aucun contenu de ticket ne sera transmis.")){return Ok(json!({"enabled":false}))}
                if epoch != policy::generation()
                    || policy::blocked()
                    || policy::profile() != self.profile
                    || web.local_source().is_none()
                {
                    return Err(PROFILE);
                }
            }
            return web.tiles(token, on);
        }
        if admin_backup::OPS.contains(&op) {
            return self.admin_backup_action(win, web, id, op, args);
        }
        if op.starts_with("relais.documents.")
            && self.guides_state.working()
            && let Some(value) = self.guide_request(web, op, args)?
        {
            return Ok(value);
        }
        if documents::OPS.contains(&op) {
            return self.documents_action(win, web, id, op, args);
        }
        if self.demo.is_none()
            && (self.records_cache.file.is_some()
                || matches!(op, "records.removeView" | "records.quality"))
            && records_cache::reads_grid(op)
        {
            if role == Role::User {
                return Err(PROFILE);
            }
            if op == "records.quality" && self.records_cache.file.is_none() {
                return Err(quality::EMPTY);
            }
            return self.live_grid(op, args);
        }
        if records_cache::OPS.contains(&op) || (op == "records.test.exit" && self.demo.is_none()) {
            return self.records_cache_action(win, op, args);
        }
        if op == "library.relais.ask" {
            return self.ask_library(win, web, id, args);
        }
        if relais_live::OPS.contains(&op)
            || (op == "library.relais.action.prepare"
                && self.demo.is_none()
                && self.relais_live.connection_active())
        {
            return self.relais_live_action(win, web, id, op, args);
        }
        if copies::OPS.contains(&op) {
            return self.copies(win, web, id, op, args);
        }
        if chat::OPS.contains(&op) {
            return self.chat_action(win, web, id, op, args);
        }
        if memory::OPS.contains(&op)
            || op == "relais.memory.list" && !self.check && self.demo.is_none()
        {
            return self.memory_action(win, web, id, op, args);
        }
        if op == "relais.kbza.status" {
            if !self.check
                && self.demo.is_none()
                && !self.power.sleeping()
                && role != Role::User
                && self.archives.source.is_some()
                && args["source"] != "live"
            {
                let name = archives::site(&self.settings.value)?;
                return Ok(
                    json!({"available":true,"installed":false,"state":"manual","installation":name,"spaces":[name],"working":false,"message":"Vocabulaire manuel du site uniquement. Aucun journal KBZA importé."}),
                );
            }
            return Ok(kbza::status(
                &pack::root()?,
                self.check || self.demo.is_some(),
                self.power.sleeping(),
                role,
            ));
        }
        if op == "relais.generation.status" {
            return self.generation_status(args);
        }
        if updates::OPS.contains(&op) {
            if let Some(exercise) = &mut self.demo {
                if role == Role::User {
                    return Err(PROFILE);
                }
                return exercise.updates.run(op, args);
            }
            updates::access(role)?;
            if matches!(op, "update.install" | "update.prepareRollback") {
                return updates::denied(op, args);
            }
        }
        if matches!(op, "library.collection.get" | "library.collection.settings")
            && let Some(d) = self.demo.as_mut()
        {
            if role == Role::User {
                return Err(PROFILE);
            }
            return d.collection_model(op, args, self.revision);
        }
        if self.demo.is_none() && op == "library.tick" && !self.due_sync() {
            return Ok(json!({"skipped":true,"simulated":false}));
        }
        if updates::OPS.contains(&op)
            || (self.demo.is_none() && archives::sharing::OPS.contains(&op))
            || archives::OPS.contains(&op)
            || (self.demo.is_none() && archives::READ.contains(&op))
        {
            return self.archive_action(win, web, id, op, args);
        }
        if demo::CONFIG_OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            let result = self
                .demo
                .as_mut()
                .ok_or("Ouvrez une simulation pour partager une configuration.")?
                .configuration(op, args, &mut self.settings.value, self.revision)?;
            if op == "configuration.apply" {
                self.revision += 1;
            }
            return Ok(result);
        }
        if weather_sites::OPS.contains(&op) {
            if op.starts_with("update.sites.") {
                return self.site_patch_action(win, web, id, op, args);
            }
            return self.weather_sites_action(op, args);
        }
        if self.demo.is_none() && demo::diary::live::schedule::changes::clashes::OPS.contains(&op) {
            return self.calendar_clashes(win, web, id, op, args);
        }
        if self.demo.is_none() && demo::diary::live::schedule::changes::OPS.contains(&op) {
            if self.journal.active() {
                return Err(PROFILE);
            }
            return self.change_agenda(web, op, args);
        }
        if self.demo.is_none() && op == "calendar.export" {
            if self.journal.active() || role == Role::User {
                return Err(PROFILE);
            }
            return self.export_agenda(win, web, args);
        }
        if self.demo.is_none() && op == "calendar.reminders.check" {
            if self.journal.active() {
                return Err(PROFILE);
            }
            return self.check_reminders(win, web, args);
        }
        if self.demo.is_none() && op == "calendar.resource.save" {
            if self.journal.active() {
                return Err(PROFILE);
            }
            return self.save_calendar_resource(web, args);
        }
        if self.demo.is_none() && op == "calendar.tickets" {
            if self.journal.active() {
                return Err(PROFILE);
            }
            return self.active_calendar_tickets(web, args);
        }
        if self.demo.is_none()
            && matches!(
                op,
                "calendar.forTicket" | "calendar.get" | "calendar.summary" | "calendar.suggest"
            )
        {
            if self.journal.active() {
                return Err(PROFILE);
            }
            return self.read_agenda(web, op, args);
        }
        if self.demo.is_none() && op == "calendar.item" {
            if self.journal.active() {
                return Err(PROFILE);
            }
            return self.calendar_item(web, args);
        }
        let op = if op == "dashboard.business.settings.get" {
            "dashboard.business.bootstrap"
        } else {
            op
        };
        if pilot::OPS.contains(&op) {
            return self.business(win, op, args);
        }
        if matches!(op, "sharing.business.resolve" | "sharing.dataset.load") {
            if role == Role::User || self.pending.is_some() || self.assistant.busy() {
                return Err(PROFILE);
            }
            let choose = op == "sharing.business.resolve";
            let demo = self.demo.as_mut().ok_or("Aucun relevé chargé.")?;
            demo.open_shared(args, choose)?;
            self.revision += 1;
            self.assistant = Assistant::default();
            self.conversation = None;
            return Ok(if choose {
                json!({"saved":true,"pending":true,"message":"Version retenue dans l’exercice local. Aucun envoi."})
            } else {
                json!({"session":self.current(),"message":"Le relevé commun est chargé dans la simulation."})
            });
        }
        if op == "sharing.business.export" {
            if self.check || role == Role::User {
                return Err(PROFILE);
            }
            let demo = self.demo.as_ref().ok_or("Aucun relevé chargé.")?;
            let data = demo.common.export(args)?;
            let path = match files::dialog(
                win,
                Some("json"),
                "GLPI-Pilot-versions-communes.json",
                "Versions JSON\0*.json\0",
            ) {
                Ok(p) => p,
                Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                Err(e) => return Err(e),
            };
            let file = path.to_str().ok_or(team::IO)?;
            let path = metrics::file_path(file, "json")?;
            if !win.confirm(&format!("Créer un nouveau fichier en clair contenant les deux versions de la simulation ?\n{file}")){return Ok(json!({"cancelled":true}))}
            team::write_checked(path, &data, false, || {
                if policy::blocked() || policy::profile() != self.profile {
                    Err(PROFILE)
                } else {
                    Ok(())
                }
            })?;
            return Ok(json!({"cancelled":false,"path":file}));
        }
        if opencode::OPS.contains(&op) {
            return self.opencode(win, web, id, op, args);
        }
        if op == "library.tick"
            && (self.demo.is_none()
                || self.editing
                || self.pending.is_some()
                || self.assistant.busy())
        {
            return Ok(json!({"skipped":true,"simulated":self.demo.is_some()}));
        }
        if self.demo.is_none()
            && matches!(
                op,
                "collect.connect"
                    | "collect.pages"
                    | "collect.inspect"
                    | "collect.table"
                    | "collect.show"
                    | "collect.hide"
                    | "collect.manual"
            )
        {
            return self.browser_request(win, web, id, op, args);
        }
        if op == "collect.run" && self.demo.is_none() {
            return self.collect_history(win, web, id, args);
        }
        if op == "collect.startup" {
            return self.collect_on_startup(win, web, id, args);
        }
        if op == "collect.startup.interrupt" {
            return self.startup_interrupt(web, args);
        }
        if demo::COLLECT_OPS.contains(&op) && op != "collect.captureDownload" {
            if role == Role::User || self.pending.is_some() || self.assistant.busy() {
                return Err(PROFILE);
            }
            let demo = self
                .demo
                .as_mut()
                .ok_or("Ouvrez la démonstration pour utiliser la collecte simulée.")?;
            let mut result = demo.collect(op, args, &mut self.settings.value, self.revision)?;
            if matches!(
                op,
                "collect.selection"
                    | "collect.manual"
                    | "collect.run"
                    | "collect.campaign"
                    | "library.loadRecords"
            ) {
                self.revision += 1;
                if matches!(op, "collect.manual" | "library.loadRecords") {
                    return Ok(self.current());
                }
                if op == "collect.run" {
                    result["session"] = self.current();
                }
            }
            return Ok(result);
        }
        if self.demo.is_none() && overview {
            let generation = policy::generation();
            let valid = || {
                !policy::blocked()
                    && policy::profile() == self.profile
                    && policy::generation() == generation
                    && web.local_source().is_some()
            };
            if !valid() {
                return Err(PROFILE);
            }
            let session = self.current();
            let result = records_cache::workload::overview::request(
                self.records_cache.file.as_mut(),
                &session,
                &self.settings.value,
                self.revision,
                role,
                op,
                args,
            );
            if !valid() {
                return Err(PROFILE);
            }
            return result;
        }
        if self.demo.is_none()
            && matches!(
                op,
                "workplace.technicians.export" | "workplace.planning.export"
            )
        {
            return self.export_technicians(win, web, id, args, op == "workplace.planning.export");
        }
        if matches!(
            op,
            "workplace.planning.export"
                | "workplace.technicians.export"
                | "collect.captureDownload"
        ) {
            if self.check || role == Role::User {
                return Err(PROFILE);
            }
            let exercise = self.demo.as_ref().ok_or("Aucun relevé chargé.")?;
            let download = op == "collect.captureDownload";
            let (data, rows) = if download {
                exercise.collect_csv()?
            } else {
                exercise.export_plan(op, args, self.revision)?
            };
            let name = if download {
                "simulation-collecte.csv"
            } else if op == "workplace.planning.export" {
                "GLPI-Repartition-simulation.csv"
            } else {
                "GLPI-Equipe-simulation.csv"
            };
            let path = match files::dialog(win, Some("csv"), name, "CSV\0*.csv\0") {
                Ok(p) => p,
                Err("Choix annulé.") => return Ok(json!({"saved":false})),
                Err(e) => return Err(e),
            };
            let file = path.to_str().ok_or(team::IO)?;
            let target = metrics::file_path(file, "csv")?;
            if !win.confirm(&format!(
                "Créer un nouveau fichier CSV en clair avec les données de la simulation ?\n{file}"
            )) {
                return Ok(json!({"saved":false}));
            }
            team::write_checked(target, &data, false, || {
                if policy::blocked() || policy::profile() != self.profile {
                    Err(PROFILE)
                } else {
                    Ok(())
                }
            })?;
            if download {
                self.demo.as_mut().ok_or(PROFILE)?.recent_collection();
                self.revision += 1;
                return Ok(
                    json!({"path":file,"session":self.current(),"simulated":true,"saved":true}),
                );
            }
            return Ok(
                json!({"saved":true,"name":path.file_name().and_then(|n|n.to_str()),"rows":rows}),
            );
        }
        if self.demo.is_none() && crate::workspace::contributions::OPS.contains(&op) {
            return self.contribution_request(win, web, id, op, args);
        }
        if op == "workspace.export" {
            let demo = self.demo.as_ref().ok_or("Aucun relevé chargé.")?;
            if self.check || role == Role::User || args.as_object().is_none_or(|o| !o.is_empty()) {
                return Err(PROFILE);
            }
            let path = match files::dialog(
                win,
                Some("jsonl"),
                "GLPI-Pilot-equipe-simulation.jsonl",
                "Contributions JSONL\0*.jsonl\0",
            ) {
                Ok(p) => p,
                Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                Err(e) => return Err(e),
            };
            let file = path.to_str().ok_or(team::IO)?;
            let path = metrics::file_path(file, "jsonl")?;
            if !win.confirm(&format!("Créer un nouveau fichier en clair avec les contributions de la simulation ?\n{file}")){return Ok(json!({"cancelled":true}))}
            team::write_checked(path, &demo.team_export()?, false, || {
                if policy::blocked() || policy::profile() != self.profile {
                    Err(PROFILE)
                } else {
                    Ok(())
                }
            })?;
            return Ok(json!({"cancelled":false,"path":file}));
        }
        if demo::SHARED_OPS.contains(&op) && role == Role::User {
            return Err(PROFILE);
        }
        if demo::terrain::tours::exports::EXPORTS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            let session = self.current();
            let demo = self.demo.as_mut().ok_or("Aucun relevé chargé.")?;
            let document = match op {
                "calendar.export" => {
                    let search =
                        demo.calendar_search(args, &session, &self.settings.value, self.revision)?;
                    demo.export_calendar(args, self.revision, search.as_ref())?
                }
                "terrain.tours.export" => demo.export_tour(args, self.revision)?,
                "terrain.tours.departure" => return demo.check_departure(args, self.revision),
                "terrain.tours.projectionExport" => demo.export_projection(args, self.revision)?,
                _ => return Err(UNAVAILABLE),
            };
            let (name, filter) = match document.ext {
                "ics" => ("GLPI-simulation.ics", "Calendrier iCalendar\0*.ics\0"),
                "html" => ("GLPI-simulation.html", "Document imprimable\0*.html\0"),
                "csv" => ("GLPI-Tournee-villes.csv", "CSV\0*.csv\0"),
                _ => return Err(UNAVAILABLE),
            };
            // Exercise the converters in checks but never summon a system dialog or publish data.
            if self.check {
                return Ok(json!({"cancelled":true,"preparedBytes":document.bytes.len()}));
            }
            let path = match files::dialog(win, Some(document.ext), name, filter) {
                Ok(p) => p,
                Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                Err(e) => return Err(e),
            };
            let file = path.to_str().ok_or(team::IO)?;
            let target = metrics::file_path(file, document.ext)?;
            if !win.confirm(&format!("Créer un nouveau fichier en clair contenant le planning ou les tickets de la simulation ?\n{file}")){return Ok(json!({"cancelled":true}))}
            team::write_checked(target, &document.bytes, false, || {
                if policy::blocked() || policy::profile() != self.profile {
                    Err(PROFILE)
                } else {
                    Ok(())
                }
            })?;
            return Ok(document.saved(demo, file));
        }
        if demo::terrain::MAP_OPS.contains(&op) {
            if role == Role::User || web.local_source().is_none() {
                return Err(PROFILE);
            }
            web.sync_tiles(self.revision, role, true);
            let session = self.current();
            let demo = self.demo.as_mut().ok_or("Aucun relevé chargé.")?;
            let preview = if op == "maps.workspace.get" {
                Some(web.preview_token()?)
            } else {
                None
            };
            let mut input = args.clone();
            if op == "maps.workspace.get"
                && let Some(keys) =
                    demo.calendar_search(args, &session, &self.settings.value, self.revision)?
            {
                input["ticketSearch"] = json!({"revision":self.revision,"indices":keys});
            }
            let mut value = demo.cartes(op, &input, self.revision, preview)?;
            if op == "maps.workspace.copyIds" {
                let text = value
                    .as_object_mut()
                    .and_then(|v| v.remove("_text"))
                    .ok_or(UNAVAILABLE)?;
                let text = text.as_str().ok_or(UNAVAILABLE)?;
                win.copy_value(self.check, || Ok(text.to_owned()), "les numéros de tickets")?;
            }
            return Ok(value);
        }
        if demo::poste::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            let copy = op == "workplace.ticket.handover" && args["copy"] == true;
            let mut input = args.clone();
            if copy {
                input["copy"] = json!(false);
            }
            let result = self.demo.as_mut().ok_or("Aucun relevé chargé.")?.poste(
                op,
                &input,
                self.revision,
            )?;
            if copy {
                let text = result["text"].as_str().ok_or(UNAVAILABLE)?;
                win.copy_value(
                    self.check,
                    || Ok(text.to_owned()),
                    "la synthèse du ticket de simulation",
                )?;
            }
            if op != "workplace.document.download" {
                return Ok(result);
            }
            let data = result["_text"].as_str().ok_or(UNAVAILABLE)?.as_bytes();
            let cancel = || json!({"simulated":true,"saved":false,"cancelled":true,"preparedBytes":data.len()});
            if self.check {
                return Ok(cancel());
            }
            let path = match files::dialog(
                win,
                Some("txt"),
                result["name"].as_str().ok_or(UNAVAILABLE)?,
                "Texte\0*.txt\0",
            ) {
                Ok(p) => p,
                Err("Choix annulé.") => return Ok(cancel()),
                Err(e) => return Err(e),
            };
            let name = path.to_str().ok_or(team::IO)?;
            let target = metrics::file_path(name, "txt")?;
            if !win.confirm(&format!(
                "Créer un nouveau fichier en clair avec la fiche de simulation ?\n{name}"
            )) {
                return Ok(cancel());
            }
            team::write_checked(target, data, false, || {
                if policy::blocked() || policy::profile() != self.profile {
                    Err(PROFILE)
                } else {
                    Ok(())
                }
            })?;
            return Ok(
                json!({"simulated":true,"saved":true,"name":path.file_name().and_then(|n|n.to_str())}),
            );
        }
        if demo::historique::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            let value = self
                .demo
                .as_mut()
                .ok_or("Aucun relevé chargé.")?
                .historique(op, args, self.revision)?;
            if op == "history.open" {
                self.revision += 1
            }
            return Ok(value);
        }
        if demo::tableaux::OPS.contains(&op)
            || (op == "dashboard.catalog" && self.demo.is_none())
            || (op == "queries.widget.add" && self.demo.is_none())
            || (matches!(
                op,
                "dashboard.selection.get" | "dashboard.business.bootstrap"
            ) && (self.demo.is_some() || self.records_cache.file.is_some()))
        {
            if role == Role::User || policy::blocked() {
                return Err(PROFILE);
            }
            let prepared;
            let args = if op == "queries.widget.add" {
                let definition =
                    self.source_query("queries.get", &json!({"id":args["queryId"]}))?;
                prepared = demo::tableaux::boards::widget_args(args, &definition)?;
                &prepared
            } else {
                args
            };
            if self.demo.is_none() && self.records_cache.file.is_some() && op == "dashboard.get" {
                self.reload_dashboard_queries()?;
            }
            if self.demo.is_none()
                && self.records_cache.file.is_none()
                && !matches!(op, "dashboard.layout.export" | "dashboard.layout.import")
            {
                if matches!(
                    op,
                    "dashboard.catalog"
                        | "dashboard.weatherSelection.save"
                        | "dashboard.weatherSelection.remove"
                ) || demo::tableaux::widget_details(op, args)
                {
                    return Err(demo::tableaux::inactive(args, self.revision));
                }
                if demo::tableaux::boards::handles(op) {
                    return self.boards.standalone(
                        op,
                        args,
                        &mut self.settings.value,
                        self.revision,
                        |value| self.pilot.save(value, role),
                    );
                }
                if op == "dashboard.selection.remember" {
                    let mut next = self.settings.value.clone();
                    let answer = demo::tableaux::saved::remember(args, &mut next, self.revision)?;
                    if answer["saved"] == true {
                        self.pilot.save(&next, role)?;
                        self.settings.value = next;
                    }
                    return Ok(answer);
                }
                return Err("Aucun relevé chargé.");
            }
            if op == "dashboard.layout.import" || op == "dashboard.layout.export" {
                let settings = self
                    .records_cache
                    .file
                    .as_ref()
                    .map_or(&self.settings.value, |f| f.settings(&self.settings.value));
                let export = op.ends_with("export");
                let bytes = if export {
                    demo::tableaux::export(settings, args)?
                } else {
                    vec![]
                };
                if self.check {
                    return Ok(json!({"cancelled":true,"preparedBytes":bytes.len()}));
                }
                let path = match files::dialog(
                    win,
                    export.then_some("json"),
                    if export { "GLPI-disposition.json" } else { "" },
                    "Disposition JSON\0*.json\0",
                ) {
                    Ok(p) => p,
                    Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                    Err(e) => return Err(e),
                };
                let name = path.to_str().ok_or(team::IO)?;
                let target = metrics::file_path(name, "json")?;
                if !export {
                    return demo::tableaux::import(
                        settings,
                        args,
                        &team::read(target, 2 * 1024 * 1024)?,
                    );
                }
                if !win.confirm(&format!(
                    "Créer un nouveau fichier de disposition en clair ?\n{name}"
                )) {
                    return Ok(json!({"cancelled":true}));
                }
                team::write_checked(target, &bytes, false, || {
                    if policy::blocked() || policy::profile() != self.profile {
                        Err(PROFILE)
                    } else {
                        Ok(())
                    }
                })?;
                return Ok(json!({"path":name}));
            }
            let mut answer = if let Some(d) = self.demo.as_mut() {
                d.tableaux(op, args, &mut self.settings.value, self.revision)?
            } else {
                let session = self.current();
                self.records_cache
                    .file
                    .as_mut()
                    .ok_or("Aucun relevé chargé.")?
                    .dispatch_board(
                        op,
                        args,
                        &session,
                        &mut self.settings.value,
                        self.revision,
                        |value| self.pilot.save(value, role),
                    )?
            };
            if op == "dashboard.copyIds" {
                let data = answer
                    .as_object_mut()
                    .and_then(|v| v.remove("_text"))
                    .ok_or(UNAVAILABLE)?;
                let text = data.as_str().ok_or(UNAVAILABLE)?;
                win.copy_value(self.check, || Ok(text.to_owned()), "les numéros de tickets")?;
            }
            return Ok(answer);
        }
        if demo::materiel::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            return self.demo.as_mut().ok_or("Aucun relevé chargé.")?.materiel(
                op,
                args,
                self.revision,
            );
        }
        if demo::requetes::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            if let Some(demo) = self.demo.as_mut() {
                return demo.requetes(op, args, self.revision);
            }
            return self.source_query(op, args);
        }
        if demo::vues::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            return self
                .demo
                .as_mut()
                .ok_or("Aucun relevé chargé.")?
                .vues(op, args, self.revision);
        }
        if demo::apprentissage::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            let value = self
                .demo
                .as_mut()
                .ok_or("Aucun relevé chargé.")?
                .apprentissage(op, args, self.revision)?;
            if matches!(op, "trial.copy" | "trial.save") {
                let text = value["text"].as_str().ok_or(UNAVAILABLE)?;
                if op == "trial.save" {
                    return self.save_document(
                        win,
                        demo::documents::File::new(
                            "epreuve-assistant",
                            "json",
                            text.as_bytes().to_vec(),
                            1,
                        ),
                    );
                }
                return match win.copy_value(
                    self.check,
                    || Ok(text.to_owned()),
                    "le rapport sans texte privé",
                ) {
                    Err("Copie annulée.") => Ok(json!({"cancelled":true,"copied":false})),
                    Err(err) => Err(err),
                    Ok(_) => Ok(json!({"copied":true})),
                };
            }
            return Ok(value);
        }
        if demo::enrichissement::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            return self
                .demo
                .as_mut()
                .ok_or("Aucun relevé chargé.")?
                .enrichissement(op, args, self.revision);
        }
        if self.demo.is_none()
            && matches!(op, "automation.get" | "automation.save" | "automation.tick")
        {
            return self.routine_request(win, web, id, op, args);
        }
        if demo::automate::OPS.contains(&op)
            || self.demo.is_some() && matches!(op, "alerts.get" | "alerts.measures" | "alerts.rows")
        {
            if role == Role::User {
                return Err(PROFILE);
            }
            return self.demo.as_mut().ok_or("Aucun relevé chargé.")?.automate(
                op,
                args,
                self.revision,
            );
        }
        if demo::objets::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            return self.demo.as_mut().ok_or("Aucun relevé chargé.")?.objets(
                op,
                args,
                self.revision,
            );
        }
        if demo::conflits::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            return self.demo.as_mut().ok_or("Aucun relevé chargé.")?.conflits(
                op,
                args,
                self.revision,
            );
        }
        if demo::correspondance::OPS.contains(&op) {
            return self.mapping_request(web, op, args);
        }
        if demo::echanges::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            let result = self.demo.as_mut().ok_or("Aucun relevé chargé.")?.echanges(
                op,
                args,
                self.revision,
            )?;
            if op == "workspace.conflict.export" {
                let bytes = result["_text"]
                    .as_str()
                    .ok_or(UNAVAILABLE)?
                    .as_bytes()
                    .to_vec();
                return self
                    .save_document(win, demo::documents::File::new("Conflit", "json", bytes, 1));
            }
            return Ok(result);
        }
        if demo::redaction::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            let result = self
                .demo
                .as_mut()
                .ok_or("Aucun relevé chargé.")?
                .redaction(op, args, self.revision)?;
            if op == "workplace.draft.copy" {
                let text = result["_text"].as_str().ok_or(UNAVAILABLE)?;
                return match win.copy_value(
                    self.check,
                    || Ok(text.to_owned()),
                    "le brouillon de simulation",
                ) {
                    Err("Copie annulée.") => Ok(json!({"cancelled":true,"copied":false})),
                    Err(err) => Err(err),
                    Ok(_) => Ok(json!({"copied":true})),
                };
            }
            return Ok(result);
        }
        if self.demo.is_none()
            && matches!(
                op,
                "queries.import.preview" | "queries.import.commit" | "queries.export"
            )
        {
            return self.query_files(win, web, id, op, args);
        }
        if matches!(op, "records.export" | "queries.results.export") && self.demo.is_none() {
            return self.export_grid(win, web, id, args, op == "queries.results.export");
        }
        if demo::documents::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            let file = self
                .demo
                .as_mut()
                .ok_or("Aucun relevé chargé.")?
                .documents(op, args, self.revision)?;
            return self.save_document(win, file);
        }
        if op == "library.tickets.total" {
            return self.ticket_total(web, id, args);
        }
        if demo::resolution::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            return self
                .demo
                .as_mut()
                .ok_or("Aucun relevé chargé.")?
                .resolution(op, args, self.revision);
        }
        if demo::collecteur::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            return self
                .demo
                .as_mut()
                .ok_or("Aucun relevé chargé.")?
                .collecteur(op, args, self.revision);
        }
        if demo::sources::OPS.contains(&op) {
            if self.demo.is_none() {
                return self.source_request(win, web, id, op, args);
            }
            if role == Role::User {
                return Err(PROFILE);
            }
            let value = self
                .demo
                .as_mut()
                .ok_or("Aucun relevé chargé.")?
                .update_source(op, args, self.revision, &mut self.settings.value)?;
            self.revision += 1;
            return Ok(value);
        }
        if demo::imports::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            let demo = self.demo.as_mut().ok_or("Aucun relevé chargé.")?;
            if op == "configuration.export" {
                let bytes = demo.config_bytes(&self.settings.value)?;
                return self.save_document(
                    win,
                    demo::documents::File::new("GLPI-Pilot-equipe", "json", bytes, 4),
                );
            }
            if op == "configuration.preview" {
                if args.get("backup").is_some() {
                    return Err("Version de configuration introuvable.");
                }
                let (name, data) = if self.check {
                    (
                        "simulation.json".to_owned(),
                        demo.config_bytes(&self.settings.value)?,
                    )
                } else {
                    let path = match files::dialog(win, None, "", "JSON\0*.json\0") {
                        Ok(p) => p,
                        Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                        Err(e) => return Err(e),
                    };
                    if policy::blocked() || policy::profile() != self.profile {
                        return Err(PROFILE);
                    }
                    let path = metrics::file_path(path.to_str().ok_or(team::IO)?, "json")?;
                    let name = path
                        .file_name()
                        .and_then(|n| n.to_str())
                        .ok_or(team::IO)?
                        .to_owned();
                    (name, team::read(path, 16 * 1024 * 1024)?)
                };
                return demo.config_read(&self.settings.value, self.revision, &name, &data);
            }
            let data = if op.ends_with(".preview") {
                if op == "queries.import.preview" && args.get("builtIn").is_some_and(|v| v != "") {
                    demo.query_templates(args["builtIn"].as_str().ok_or("Pack métier inconnu.")?)?
                } else if self.check {
                    if op.starts_with("queries.") {
                        demo.query_pack(&json!({}))?.0
                    } else {
                        demo.inventory_data()?.0
                    }
                } else {
                    let path = match files::dialog(win, None, "", "JSON\0*.json\0") {
                        Ok(p) => p,
                        Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                        Err(e) => return Err(e),
                    };
                    if policy::blocked() || policy::profile() != self.profile {
                        return Err(PROFILE);
                    }
                    let path = metrics::file_path(path.to_str().ok_or(team::IO)?, "json")?;
                    team::read(
                        path,
                        if op.starts_with("queries.") {
                            2097152
                        } else {
                            4194304
                        },
                    )?
                }
            } else {
                Vec::new()
            };
            return demo.imports(op, args, self.revision, &data);
        }
        if demo::demandes::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            return self.demo.as_mut().ok_or("Aucun relevé chargé.")?.demandes(
                op,
                args,
                self.revision,
            );
        }
        if journal::OPS.contains(&op) {
            return self.journal_action(win, op, args);
        }
        if demo::banc::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            if self.demo.is_none() {
                return self.local_bench(win, id, op, args);
            }
            let demo = self.demo.as_mut().ok_or("Aucun relevé chargé.")?;
            if matches!(op, "relais.bench.save" | "relais.bench.template") {
                let (name, data) = if op == "relais.bench.save" {
                    ("rapport-banc", demo.bench_report(self.revision, role)?)
                } else {
                    ("questions", bench::template().into_bytes())
                };
                return self.save_document(win, demo::documents::File::new(name, "json", data, 1));
            }
            let bytes = if op == "relais.bench.load" {
                if self.check {
                    bench::template().into_bytes()
                } else {
                    let path = match files::dialog(win, None, "", "JSON\0*.json\0") {
                        Ok(p) => p,
                        Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                        Err(e) => return Err(e),
                    };
                    if policy::blocked() || policy::profile() != self.profile {
                        return Err(PROFILE);
                    }
                    let path = metrics::file_path(path.to_str().ok_or(team::IO)?, "json")?;
                    team::read(path, 1024 * 1024)?
                }
            } else {
                Vec::new()
            };
            return demo.banc(op, args, self.revision, role, &bytes);
        }
        if demo::rapports::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            let demo = self.demo.as_mut().ok_or("Aucun relevé chargé.")?;
            if op == "reports.export" {
                let file = demo.rapport_export(args, &self.settings.value, self.revision)?;
                return self.save_document(win, file);
            }
            return demo.rapports(op, args, &mut self.settings.value, self.revision);
        }
        if demo::synthese::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            return self.demo.as_mut().ok_or("Aucun relevé chargé.")?.synthese(
                op,
                args,
                self.revision,
            );
        }
        if self.demo.is_none() && records_cache::technicians::OPS.contains(&op) {
            let answer = self.technicians(web, op, args)?;
            if op == "workplace.planning.handover" && args["copy"] == true {
                let text = answer["text"].as_str().ok_or(UNAVAILABLE)?;
                win.copy_value(self.check, || Ok(text.to_owned()), "la passation préparée")?;
            }
            return Ok(answer);
        }
        if self.demo.is_none() && op == "workplace.scope" {
            return self.workplace_scope();
        }
        if demo::identity::OPS.contains(&op) {
            if self.demo.is_none() {
                return self.active_identity(web, op, args, identity_notice);
            }
            if role == Role::User {
                return Err(PROFILE);
            }
            let demo = self.demo.as_mut().ok_or("Aucun relevé chargé.")?;
            let result = demo.identity(op, args, self.revision)?;
            if op != "identity.get" {
                self.settings.value["dashboard"]["personalTechnician"] =
                    if op == "calendar.identity" {
                        result["personalTechnician"].clone()
                    } else {
                        result["key"].clone()
                    };
            }
            return Ok(result);
        }
        if demo::terrain::reference::OPS.contains(&op)
            || (op == "terrain.reference.lookup"
                && args["saved"] != true
                && matches!(args["kind"].as_str(), Some("site" | "city" | "building")))
        {
            if role == Role::User {
                return Err(PROFILE);
            }
            let demo = self.demo.as_mut().ok_or("Aucun relevé chargé.")?;
            if op == "terrain.reference.import" {
                if self.check {
                    let table = demo.ref_table(args, self.revision)?;
                    let bytes =
                        table.export(&(0..table.rows().len()).collect::<Vec<_>>(), "csv")?;
                    return demo.import_reference(args, self.revision, "simulation.csv", &bytes);
                }
                let path = match files::dialog(win, None, "", "CSV\0*.csv\0") {
                    Ok(p) => p,
                    Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                    Err(e) => return Err(e),
                };
                if policy::blocked() || policy::profile() != self.profile {
                    return Err(PROFILE);
                }
                let path = metrics::file_path(path.to_str().ok_or(team::IO)?, "csv")?;
                let name = path.file_name().and_then(|n| n.to_str()).ok_or(team::IO)?;
                return demo.import_reference(
                    args,
                    self.revision,
                    name,
                    &team::read(path, 8 * 1024 * 1024)?,
                );
            }
            let result = demo.references(op, args, self.revision)?;
            if op == "terrain.reference.apply" {
                self.revision += 1;
            }
            return Ok(result);
        }
        if demo::terrain::tours::OPS.contains(&op) {
            if role == Role::User {
                return Err(PROFILE);
            }
            let session = self.current();
            let demo = self.demo.as_mut().ok_or("Aucun relevé chargé.")?;
            let search = if matches!(op, "terrain.tours.createFromSearch" | "terrain.tours.list") {
                demo.calendar_search(args, &session, &self.settings.value, self.revision)?
            } else {
                None
            };
            return demo.tours(op, args, self.revision, search);
        }
        if demo::TERRAIN_OPS.contains(&op)
            || demo::PLAN_OPS.contains(&op)
            || demo::PEOPLE_OPS.contains(&op)
            || demo::LIBRARY_OPS.contains(&op)
            || demo::SHARED_OPS.contains(&op)
            || demo::READER_OPS.contains(&op)
            || demo::FORM_OPS.contains(&op)
            || op.starts_with("records.") && op != "records.test.exit"
            || op.starts_with("calendar.") && op != "calendar.summary"
            || matches!(
                op,
                "calendar.summary"
                    | "workplace.scope"
                    | "workplace.overview"
                    | "workplace.overview.rows"
            ) && self.demo.is_some()
        {
            let session = self.current();
            let result = self.demo.as_mut().ok_or("Aucun relevé chargé.")?.read(
                op,
                args,
                &session,
                &self.settings.value,
                self.revision,
            )?;
            if op == "workplace.planning.handover" && args["copy"] == true {
                let text = result["text"].as_str().ok_or(UNAVAILABLE)?;
                win.copy_value(
                    self.check,
                    || Ok(text.to_owned()),
                    "la passation de l’exercice",
                )?;
            }
            if op == "workplace.actions.confirm"
                || matches!(op, "terrain.review.correct" | "terrain.correction.apply")
                    && result.get("removed").is_some()
            {
                self.revision += 1;
            }
            return Ok(result);
        }
        if distribution::OPS.contains(&op) {
            return self.distribution(win, web, id, op, args);
        }
        if catalogue::OPS.contains(&op) {
            return self.model_action(win, web, id, op, args);
        }
        if self.catalogue.busy()
            && matches!(
                op,
                "assistant.ask"
                    | "relais.warm"
                    | "profile.configure"
                    | "profile.select"
                    | "simulation.start"
            )
        {
            return Err("Terminez ou interrompez le transfert en cours.");
        }
        if acceleration::OPS.contains(&op) {
            return self.accelerator(win, web, id, op, args);
        }
        Ok(match op {
            "host.assist" => return self.assist(win, web, id, args),
            "app.demo" | "records.test.exit" => return self.switch_exercise(op == "app.demo"),
            "app.bootstrap" => {
                self.startup_source()?;
                self.started = true;
                {
                    let mut data = bootstrap(self.profile, self.revision, &self.settings.value);
                    data["session"] = self.current();
                    if !self.check
                        && let Some(entries) = data["capabilities"].as_array_mut()
                    {
                        entries.retain(|e| {
                            !matches!(
                                e.as_str(),
                                Some("assistant.ask" | "relais.agent.ask" | "relais.warm")
                            )
                        });
                    }
                    data["externalAssistant"] = json!(!self.check || check::tabs_enabled());
                    data["tabbedDesk"] =
                        json!((!self.check || check::tabs_enabled()) && role != Role::User);
                    let offer = self.startup_open(web)?;
                    if role != Role::User {
                        data["startupCollection"] = offer;
                        if let Ok(mut snapshot) = self.operations(false)
                            && let Some(entries) = snapshot["entries"].as_array_mut()
                        {
                            entries.truncate(30);
                            data["operations"] = snapshot["entries"].take();
                        }
                        if let Ok(state) = self.distribution_state() {
                            data["deployment"] = state;
                        }
                    }
                    data
                }
            }
            "app.ready" => {
                self.ready = true;
                json!({"ready":true,"engine":self.engine})
            }
            "app.closeReady" => {
                let data = self
                    .close
                    .close_ready(args)
                    .map_err(|_| "Demande de fermeture expirée.")?;
                self.delay = None;
                data
            }
            "host.editor" => {
                self.editing = args["open"].as_bool().ok_or("État invalide.")?;
                json!({"updated":true})
            }
            "host.screens" => screens::available()?,
            "host.screen" => {
                win.move_to(args["id"].as_str().ok_or("Écran invalide.")?)?;
                json!({"moved":true})
            }
            "app.copy" => launch::copy(args, |text| win.copy_message(self.check, text))?,
            "app.appearance" => {
                self.settings.appearance(args, role, self.demo.is_some())?;
                self.settings.value.clone()
            }
            "session.get" => self.current(),
            "settings.get" => self.settings.value.clone(),
            "operations.list" => return self.operations(false),
            "components.list" => {
                let base = if self.check || self.demo.is_some() || role == Role::User {
                    None
                } else {
                    Some(work::local(false)?)
                };
                updates::offline::list(&pack::root()?, base.as_deref())
            }

            "app.close" => {
                unsafe {
                    PostMessageW(win.hwnd, WM_CLOSE, 0, 0);
                }
                json!({"closing":true})
            }
            "profile.select" | "profile.configure" => {
                let machine = op == "profile.configure";
                let target = args[if machine { "assigned" } else { "audience" }]
                    .as_str()
                    .and_then(Role::parse)
                    .ok_or(PROFILE)?;
                let next = policy::change(
                    self.profile,
                    target,
                    machine,
                    self.check
                        || self.demo.is_some()
                        || self.pending.is_some()
                        || self.admin_backup.preparing()
                        || self.assistant.busy(),
                    || {
                        let audience = policy::label(target);
                        if machine {
                            win.confirm(&format!("Définir « {audience} » comme profil GLPI Pilot par défaut de ce poste ? Le profil imposé à chaque compte reste prioritaire."))
                        } else {
                            win.confirm(&format!("Utiliser le profil « {audience} » pour ce compte ? La fenêtre sera rouverte et la conversation fermée."))
                        }
                    },
                )?;
                self.change = true;
                self.revision += 1;
                json!({"profile":next,"session":session(next,self.revision)})
            }
            "operations.cancel" => return self.cancel_operations(web),
            "relais.agent.unload" => {
                self.power.unload(self.check, false, &mut self.assistant)?;
                json!({"sleeping":true})
            }
            "relais.agent.resume" => {
                self.power.resume(self.check, false, false)?;
                json!({"sleeping":self.power.sleeping()})
            }
            "relais.warm" => {
                if self.demo.is_none()
                    && !self.power.sleeping()
                    && !self.assistant.busy()
                    && args["useModel"] != false
                {
                    self.power.warm()?;
                }
                Value::Null
            }
            "relais.agent.status" => return self.model_status(win, web),
            "library.relais.status" => {
                let mut installations = Vec::new();
                if self.demo.is_none()
                    && let Ok(site) = archives::site(&self.settings.value)
                {
                    installations.push(site);
                }
                let installed = self.demo.is_none() && crate::assistant::pack().is_ok();
                json!({
                    "installations": installations,
                    "documentsAvailable": !self.check && self.demo.is_none() && role != Role::User && !installations.is_empty(),
                    "installed": installed,
                    "model": if installed { "Modèle local installé" } else { "" }
                })
            }
            "assistant.ask" => return self.ask(id, args),
            _ => return home::read(op, args, &self.settings.value, self.revision),
        })
    }
    fn tick(
        &mut self,
        win: &Window,
        web: &Original,
        log: &mut Option<&mut std::fs::File>,
    ) -> Result<()> {
        if let Some((token, start)) = &self.delay
            && start.elapsed() >= bridge::CLOSE_DELAY
            && self.close.mark_delayed(token)
        {
            event(web, "app.closeDelayed", json!({"token":token}))?;
        }
        let _ = self.power.poll();
        self.calendar_reminders_tick(web);
        self.briefing_tick(win, web)?;
        self.private_tick(web);
        if self.preview.as_ref().is_some_and(|view| {
            self.change
                || policy::blocked()
                || web.local_source().is_none()
                || policy::profile() != self.profile
                || self.profile.active() == Role::User
                || !view.live(self.revision, &self.settings.value)
        }) {
            self.preview = None;
        }
        self.journal_tick(web)?;
        self.exam_tick(web)?;
        self.provider_tick(web)?;
        self.live_tick(web)?;
        self.recover_job();
        self.guide_tick(web)?;
        self.model_tick(web)?;
        self.archive_tick(win, web)?;
        self.admin_tick(web)?;
        self.component_tick(web)?;
        for _ in 0..bridge::MAX_PENDING {
            let Some(msg) = web.receive() else { break };
            let request = match Original::parse(&msg, &ACCEPTED) {
                Ok(r) => r,
                Err(e) => {
                    if let Some(reply) = e.reply() {
                        web.send(&reply)?
                    }
                    continue;
                }
            };
            match request {
                Request::Cancel { id } => self.stop_job(web, &id, false)?,
                Request::Call { id, op, args } => {
                    if self.deferred(&id) {
                        continue;
                    }
                    if op == "assistant.ask"
                        && self.pending.is_some()
                        && self.conversation.as_ref().is_some_and(|(key, _)| {
                            args["conversationId"]
                                .as_str()
                                .is_some_and(|new| new != key)
                        })
                        && let Some(previous) = self.pending.take()
                    {
                        self.assistant.cancel();
                        reply(web, &previous, Err(glpi_pilot::models::local::CANCELLED))?;
                    }
                    if !self.check {
                        let name = if op == "pilot.console.run" {
                            match args["line"].as_str() {
                                Some("help") => "help",
                                Some(s) => glpi_pilot::console::Command::parse(s)
                                    .map_or("unknown", |cmd| cmd.name()),
                                None => "unknown",
                            }
                        } else {
                            ACCEPTED
                                .iter()
                                .copied()
                                .find(|&n| n == op)
                                .unwrap_or("unknown")
                        };
                        web.begin_audit(&id, self.revision, name);
                    }
                    let recording = self.journal.active();
                    let turn = if matches!(
                        op.as_str(),
                        "pilot.desktop" | "pilot.console.run" | "pilot.assistant.open"
                    ) {
                        self.journal.capture(&op, &Value::Null)
                    } else {
                        self.journal.capture(&op, &args)
                    };
                    let previous_layout = ((demo::tableaux::boards::handles(&op)
                        && op != "dashboard.layout.get")
                        || op == "dashboard.presentation.save")
                        .then(|| self.settings.value["dashboard"].clone());
                    let prior_revision = self.revision;
                    // Notice metadata is scoped to this request, never sent as part of the command response.
                    let mut identity_notice = None;
                    let mut answer = self.call(win, web, &id, &op, &args, &mut identity_notice);
                    web.sync_tiles(
                        self.revision,
                        self.profile.active(),
                        self.demo.is_some() || self.records_cache.testing(),
                    );
                    web.sync_map_versions(
                        self.terrain_book.map_versions(self.records_cache.testing()),
                    );
                    if let Some(f) = log {
                        writeln!(
                            f,
                            "gui {op} {}",
                            answer.as_ref().err().copied().unwrap_or("ok")
                        )?;
                    }
                    if self.deferred(&id) {
                        self.admitted(&id);
                        continue;
                    }
                    if let Ok(v) = &mut answer {
                        self.journal_answer(web, turn, v)?;
                    } else if recording && !self.journal.active() && web.local_source().is_some() {
                        event(web, "relais.journal.changed", self.journal.view())?;
                    }
                    if answer.is_ok() {
                        if previous_layout.is_some_and(|p| p != self.settings.value["dashboard"]) {
                            event(
                                web,
                                "settings.changed",
                                json!({"settings":self.settings.value,"revision":self.revision}),
                            )?;
                        }
                        match op.as_str() {
                            name if self.demo.is_none()
                                && !demo::requetes::changes(name).is_empty() =>
                            {
                                for &topic in demo::requetes::changes(name) {
                                    if topic == "session.changed" && self.revision == prior_revision
                                    {
                                        continue;
                                    }
                                    let payload = if topic == "session.changed" {
                                        self.current()
                                    } else {
                                        json!({"revision":self.revision,"settings":self.settings.value})
                                    };
                                    event(web, topic, payload)?;
                                }
                            }
                            "calendar.resource.save" if self.demo.is_none() => {
                                if prior_revision != self.revision {
                                    event(web, "session.changed", self.current())?;
                                    event(
                                        web,
                                        "settings.changed",
                                        json!({"settings":self.settings.value,"revision":self.revision}),
                                    )?;
                                    event(
                                        web,
                                        "workplace.changed",
                                        json!({"revision":self.revision}),
                                    )?;
                                } else if answer.is_ok() && args["chooseAsMe"] == true {
                                    event(
                                        web,
                                        "workplace.changed",
                                        json!({"revision":self.revision}),
                                    )?;
                                }
                                if let Ok(result) = &answer {
                                    event(
                                        web,
                                        "calendar.changed",
                                        json!({"resource":result["resource"]["key"]}),
                                    )?
                                }
                            }
                            "identity.set"
                            | "identity.create"
                            | "identity.clear"
                            | "calendar.identity"
                            | "workplace.technicians.me"
                                if self.demo.is_none() =>
                            {
                                let key = answer
                                    .as_ref()
                                    .ok()
                                    .and_then(|v| {
                                        v.get("key").or_else(|| v.get("personalTechnician"))
                                    })
                                    .and_then(Value::as_str)
                                    .unwrap_or_default();
                                let mut settings = self.settings.value.clone();
                                settings["dashboard"]["personalTechnician"] = json!(key);
                                for &topic in records_cache::people::identity_events(
                                    prior_revision != self.revision,
                                ) {
                                    let value = match topic {
                                        "session.changed" => self.current(),
                                        "settings.changed" => {
                                            json!({"settings":settings,"revision":self.revision})
                                        }
                                        "workplace.changed" => json!({"revision":self.revision}),
                                        _ => identity_notice
                                            .take()
                                            .unwrap_or_else(|| json!({"identity":key})),
                                    };
                                    event(web, topic, value)?;
                                }
                            }
                            "library.settings.save" | "library.sync" => event(
                                web,
                                "library.changed",
                                json!({"simulated":self.demo.is_some()}),
                            )?,
                            "library.tick"
                                if answer.as_ref().is_ok_and(|v| v["skipped"] != true) =>
                            {
                                event(web, "library.changed", json!({"simulated":true}))?
                            }
                            "dashboard.selection.remember"
                            | "dashboard.weatherSelection.save"
                            | "dashboard.weatherSelection.remove" => {
                                // A board change invalidates its run, not the source revision.
                                if let Ok(result) = &answer
                                    && result["saved"] == true
                                {
                                    event(
                                        web,
                                        "settings.changed",
                                        json!({"settings":result["settings"],"revision":self.revision}),
                                    )?;
                                }
                            }
                            "settings.save" | "collect.selection" | "collect.pick" => event(
                                web,
                                "settings.changed",
                                json!({"settings":self.settings.value,"revision":self.revision}),
                            )?,
                            "populations.import.commit" if self.demo.is_some() => {
                                event(web, "populations.changed", Value::Null)?
                            }
                            "cache.clear" => {
                                event(web, "cache.changed", json!({"cleared":true}))?;
                            }
                            "records.import" | "records.test.import"
                                if answer.as_ref().is_ok_and(|v| {
                                    v["cancelled"] == true
                                        || v["readyToImport"] == true
                                        || v["selectionRequired"] == true
                                }) => {}
                            "mapping.save" => {
                                event(web, "session.changed", self.current())?;
                                if answer
                                    .as_ref()
                                    .is_ok_and(|v| v["target"] == "CurrentConfiguration")
                                {
                                    event(
                                        web,
                                        "settings.changed",
                                        json!({"settings":self.settings.value,"revision":self.revision}),
                                    )?;
                                }
                            }
                            "records.import" => {
                                let error = &self.records_cache.cache_error;
                                let update = if error.is_empty() {
                                    json!({"saved":true})
                                } else {
                                    json!({"saved":false,"message":error})
                                };
                                event(web, "cache.changed", update)?;
                                event(web, "session.changed", self.current())?;
                            }
                            "cache.restore" | "records.file.close" | "records.test.import" => {
                                event(web, "session.changed", self.current())?;
                            }
                            "history.open"
                            | "collect.campaign"
                            | "collect.run"
                            | "collect.manual"
                            | "library.loadRecords" => {
                                event(web, "session.changed", self.current())?
                            }
                            "collect.captureDownload"
                                if answer.as_ref().is_ok_and(|v| v["saved"] == true) =>
                            {
                                event(web, "session.changed", self.current())?
                            }
                            "workspace.save"
                            | "workspace.remove"
                            | "workspace.publishConfiguration"
                            | "workspace.publishStatistics"
                            | "workspace.publishTour"
                            | "workspace.publishDispatch"
                            | "workspace.publishTechnicians"
                            | "workspace.publishPersonalNote" => {
                                event(web, "library.changed", json!({"team":true}))?
                            }
                            "workspace.operation.apply"
                                if answer.as_ref().is_ok_and(|v| v["route"] == "planning") =>
                            {
                                event(web, "workplace.changed", json!({"revision":self.revision}))?
                            }
                            "sharing.dataset.load" | "sharing.business.resolve" => {
                                event(web, "session.changed", self.current())?;
                                event(web, "library.changed", json!({"shared":true}))?;
                                event(web, "calendar.changed", json!({"shared":true}))?;
                            }
                            "terrain.review.correct" | "terrain.correction.apply"
                                if answer.as_ref().is_ok_and(|v| v.get("removed").is_some()) =>
                            {
                                event(web, "session.changed", self.current())?
                            }
                            "update.sites.apply" => {
                                event(
                                    web,
                                    "terrain.reference.changed",
                                    json!({"revision":self.revision}),
                                )?;
                            }
                            "terrain.reference.apply" if self.demo.is_none() => {}
                            "terrain.reference.apply" | "workplace.actions.confirm" => {
                                event(web, "session.changed", self.current())?;
                            }
                            "sources.capture" | "sources.save" | "sources.remove"
                            | "sources.select" | "app.demo" | "records.test.exit" => {
                                event(web, "session.changed", self.current())?;
                                event(
                                    web,
                                    "settings.changed",
                                    json!({"settings":self.settings.value,"revision":self.revision}),
                                )?;
                            }
                            "configuration.apply"
                            | "dashboard.business.profile.apply"
                            | "dashboard.business.settings.save" => {
                                event(web, "session.changed", self.current())?;
                                event(
                                    web,
                                    "settings.changed",
                                    json!({"settings":self.settings.value,"revision":self.revision}),
                                )?;
                            }
                            "app.appearance" | "deployment.apply" => event(
                                web,
                                "settings.changed",
                                json!({"settings":self.settings.value,"revision":self.revision}),
                            )?,
                            "relais.chat.save" => {
                                if let Ok(v) = answer.as_ref() {
                                    event(
                                        web,
                                        "relais.chat.changed",
                                        json!({
                                            "revision": v["configuration"]["revision"],
                                            "audience": v["active"]["audience"],
                                            "name": v["active"]["name"]
                                        }),
                                    )?;
                                }
                            }
                            "relais.journal.start"
                            | "relais.journal.mark"
                            | "relais.journal.stop"
                            | "relais.journal.delete" => {
                                event(web, "relais.journal.changed", self.journal.view())?;
                            }
                            "admin.local.reset" => {
                                event(web, "library.changed", json!({"reset":true}))?;
                                if answer.as_ref().is_ok_and(|v| v["includeTeam"] == true) {
                                    event(web, "calendar.changed", json!({"reset":true}))?;
                                }
                            }
                            "backup.restore" => {
                                event(web, "library.changed", json!({"restored":true}))?;
                                event(web, "calendar.changed", json!({"restored":true}))?;
                            }
                            "relais.agent.unload" | "relais.agent.resume" => event(
                                web,
                                "relais.power",
                                json!({"sleeping":self.power.sleeping()}),
                            )?,
                            _ => (),
                        }
                        if op == "relais.agent.unload"
                            && let Some(pending) = self.pending.take()
                        {
                            reply(web, &pending, Err(glpi_pilot::models::local::CANCELLED))?;
                        }
                    }
                    let operation_message = match (&*op, &answer) {
                        ("admin.sites.export", Err(reason)) => {
                            records_cache::terrain_book::patches::displayed_error(reason)
                        }
                        (
                            "queries.save" | "queries.preview" | "queries.import.preview",
                            Err(reason),
                        ) if self.demo.is_none() => self.query_message(reason),
                        ("workplace.ticket.open", Err(reason)) => {
                            records_cache::personal::opening::numbered_error(&args, reason)
                        }
                        (_, Err(reason))
                            if self.demo.is_none()
                                && records_cache::population_book::OPS.contains(&op.as_str()) =>
                        {
                            self.population_book.message(reason)
                        }
                        _ => None,
                    };
                    if let Some(message) = operation_message {
                        web.send(&json!({"id":id,"ok":false,"error":{"code":"OPERATION_FAILED","message":message}}).to_string())?;
                    } else {
                        reply(web, &id, answer)?;
                    }
                    if self.change || self.close.ready() {
                        break;
                    }
                }
            }
        }
        self.picture_tick(web)?;
        if let Some(response) = self.assistant.poll()
            && let Some(id) = self.pending.take()
        {
            let answer = if policy::profile() == self.profile && !policy::blocked() {
                response.and_then(|_| self.answer())
            } else {
                Err(PROFILE)
            };
            reply(web, &id, answer)?;
        }
        Ok(())
    }
    fn close(&mut self, web: &Original) -> Result<()> {
        if let Some(job) = self.startup.held_job() {
            self.startup.forget(&job);
            let _ = self.stop_job(web, &job, true);
        }
        self.relais_live.clear();
        self.guides_state.clear();
        self.admin_backup.stop();
        self.catalogue.cancel_extra();
        self.catalogue.cancel(true);
        self.catalogue.cancel(false);
        self.archives.cancel();
        self.component.cancel();
        self.picture = None;
        if let Some(token) = self
            .close
            .request(u128::from_str_radix(&team::guid()?, 16)?.to_be_bytes())
        {
            event(web, "app.beforeClose", json!({"token":token}))?;
            self.delay = Some((token, Instant::now()));
        }
        Ok(())
    }
}
fn resize(win: &Window, web: &Original) -> Result<()> {
    let mut area = RECT::default();
    unsafe {
        GetClientRect(win.hwnd, &mut area);
    }
    web.resize(Bounds {
        left: 0,
        top: 0,
        right: area.right.max(1),
        bottom: area.bottom.max(1),
    })
}
pub(super) fn run(mut log: Option<&mut std::fs::File>) -> Result<()> {
    let check = log.is_some();
    let win = Window::new(check, true)?;
    let mut launch = startup::Offer::new();
    'reopen: loop {
        let mut host = Host::new(check)?;
        host.startup = std::mem::replace(&mut launch, startup::Offer::new());
        let web = Original::new(Parent(win.hwnd), &ACCEPTED)?;
        host.engine = web.engine.clone();
        resize(&win, &web)?;
        let mut test = check::Check::default();
        loop {
            let cmd = win.next();
            if policy::needs_clear() || policy::profile() != host.profile {
                let _ = host.startup.release();
                launch = std::mem::replace(&mut host.startup, startup::Offer::new());
                drop(host);
                drop(web);
                while policy::blocked() {
                    if matches!(win.next(), QUIT | END_LOOP) {
                        return Ok(());
                    }
                }
                continue 'reopen;
            }
            match cmd {
                END_LOOP => return Err(FAILED.into()),
                QUIT if check => return Err("Essai interrompu.".into()),
                QUIT if !host.ready => return Ok(()),
                QUIT => {
                    // A normal close first collects the layout, before the
                    // editor flush returns all controls to the main document.
                    if !check && web.local_source().is_some() {
                        let _ = host.remember(win.hwnd, None);
                    }
                    host.close(&web)?;
                }
                RESIZE => resize(&win, &web)?,
                screens::PLACE if !check => {
                    let _ = win.place_window();
                }
                screens::CHOOSE if !check => {
                    let _ = win.pick_screen();
                }
                TOOLS
                    if !check
                        && host.demo.is_none()
                        && !policy::blocked()
                        && policy::cap() == host.profile.active() =>
                {
                    std::process::Command::new(std::env::current_exe()?)
                        .arg("--outils")
                        .spawn()?;
                }
                TICK if !policy::blocked() => {
                    host.tick(&win, &web, &mut log)?;
                    host.window_tick(&win, &web);
                    if host.change {
                        let _ = host.startup.release();
                        launch = std::mem::replace(&mut host.startup, startup::Offer::new());
                        continue 'reopen;
                    }
                    if let Some(f) = &mut log {
                        test.step(&web, &mut host, f)?;
                    }
                    if host.close.ready() {
                        if !check {
                            let _ = win.save_screen();
                        }
                        return Ok(());
                    }
                }
                _ => (),
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn original_cold_bootstrap_and_requester_ceiling() {
        let settings = preferences::defaults();
        for role in [Role::Admin, Role::Tech, Role::User] {
            let p = Profile::from_assignment(Some((role, role, false)), None);
            let root = bootstrap(p, 1, &settings);
            let caps = root["capabilities"].as_array().unwrap();
            assert!(caps.contains(&json!("assistant.ask")));
            assert!(caps.contains(&json!("assistant.picture.read")));
            assert!(caps.contains(&json!("relais.chat.status")));
            assert!(caps.contains(&json!("relais.memory.dismiss")));
            assert!(caps.contains(&json!("relais.memory.feedback")));
            assert!(caps.contains(&json!("relais.agent.connect")));
            assert!(caps.contains(&json!("relais.agent.ask")));
            assert_eq!(
                caps.contains(&json!("relais.chat.save")),
                role != Role::User
            );
            assert!(!caps.contains(&json!("app.ready")));
            assert_eq!(root["session"]["administration"], role == Role::Admin);
            assert_eq!(
                root["settings"].get("sources").is_none(),
                role == Role::User
            );
            assert_eq!(caps.contains(&json!("app.appearance")), role != Role::User);
            for &op in &demo::demandes::OPS[2..] {
                assert!(op.starts_with("relais.ticket.create.") && permissions::user_operation(op));
                assert!(caps.contains(&json!(op)));
            }
            for &op in demo::CONFIG_OPS
                .iter()
                .chain(&acceleration::OPS)
                .chain(&distribution::OPS)
                .chain(opencode::OPS)
                .chain(demo::COLLECT_OPS)
                .chain(demo::TERRAIN_OPS)
                .chain(demo::terrain::tours::OPS)
                .chain(demo::terrain::tours::exports::EXPORTS)
                .chain(demo::terrain::reference::OPS)
                .chain(demo::terrain::MAP_OPS)
                .chain(demo::identity::OPS)
                .chain(demo::PLAN_OPS)
                .chain(demo::poste::OPS)
                .chain(demo::historique::OPS)
                .chain(demo::tableaux::OPS)
                .chain(demo::materiel::OPS)
                .chain(demo::requetes::OPS)
                .chain(demo::vues::OPS)
                .chain(demo::apprentissage::OPS)
                .chain(demo::enrichissement::OPS)
                .chain(demo::automate::OPS)
                .chain(demo::objets::OPS)
                .chain(demo::conflits::OPS)
                .chain(demo::correspondance::OPS)
                .chain(demo::echanges::OPS)
                .chain(demo::redaction::OPS)
                .chain(demo::documents::OPS)
                .chain(demo::resolution::OPS)
                .chain(demo::collecteur::OPS)
                .chain(demo::sources::OPS)
                .chain(demo::imports::OPS)
                .chain(&demo::demandes::OPS[..2])
                .chain(demo::banc::OPS)
                .chain(journal::OPS)
                .chain(demo::rapports::OPS)
                .chain(admin_backup::OPS)
                .chain(documents::OPS)
                .chain(records_cache::OPS)
                .chain(&relais_live::OPS[2..])
                .chain(copies::OPS)
                .chain(demo::synthese::OPS)
                .chain(demo::PEOPLE_OPS)
                .chain(pilot::OPS)
                .chain(weather_sites::OPS)
                .chain(&[
                    "sharing.datasets",
                    "sharing.dataset.load",
                    "sharing.business.conflict",
                    "sharing.business.status",
                    "sharing.business.resolve",
                    "sharing.business.export",
                ])
            {
                assert_eq!(caps.contains(&json!(op)), role != Role::User, "{op}");
            }
        }
        for op in OPS.iter() {
            assert!(KNOWN.contains(op), "{op}");
        }
    }
}
