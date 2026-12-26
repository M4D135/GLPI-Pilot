//! Portable operator checks from PilotApplication.OperatorProfile, Foundation
//! and AdministrationCapabilities. Only trusted host state belongs here. The
//! application registry lists real handlers, never a list supplied by the page
//! or the migration inventory. Passing these checks does not authorize a GLPI
//! read or write: each handler still checks its source, arguments and consent.

use serde::Serialize;

const USER_OPERATIONS: &[&str] = &[
    "app.bootstrap",
    "app.close",
    "session.get",
    "profile.select",
    "profile.configure",
    "operations.cancel",
    "assistant.ask",
    "assistant.picture.read",
    "relais.agent.unload",
    "relais.agent.resume",
    "relais.warm",
    "relais.agent.status",
    "relais.agent.ask",
    "relais.agent.connect",
    "relais.chat.status",
    "relais.generation.status",
    "relais.kbza.status",
    "relais.kbza.operation",
    "relais.memory.list",
    "relais.memory.save",
    "relais.memory.dismiss",
    "relais.memory.feedback",
    "relais.memory.correct",
    "relais.memory.forget.preview",
    "relais.memory.clear.preview",
    "relais.memory.forget",
    "relais.ticket.create.prepare",
    "relais.ticket.create.confirm",
    "relais.ticket.create.cancel",
];

pub fn user_operation(name: &str) -> bool {
    USER_OPERATIONS.contains(&name)
}

// MainForm handles these separately, e.g. app.closeReady after a draft save.
fn host_operation(name: &str) -> bool {
    matches!(
        name,
        "app.ready"
            | "app.closeReady"
            | "host.screens"
            | "host.screen"
            | "host.editor"
            | "host.assist"
    )
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "lowercase")]
pub enum Role {
    #[default]
    User,
    Tech,
    Admin,
}

impl Role {
    pub fn parse(name: &str) -> Option<Self> {
        match name {
            "user" => Some(Self::User),
            "tech" => Some(Self::Tech),
            "admin" => Some(Self::Admin),
            _ => None,
        }
    }

    pub fn choices(self) -> &'static [Self] {
        match self {
            Self::User => &[Self::User],
            Self::Tech => &[Self::Tech, Self::User],
            Self::Admin => &[Self::Admin, Self::Tech, Self::User],
        }
    }

    /// Access.Of: a UI mode can narrow a technical account's answers. It
    /// cannot grant access to technical tickets or change the Windows profile.
    pub fn published_only(self, mode: &str) -> bool {
        self == Self::User || mode == "requester"
    }

    /// AskRelaisAgentAsync also rejects messages sent by a stale WebView.
    pub fn matches_audience(self, audience: Option<&str>) -> bool {
        match audience {
            None => true,
            Some("it") => self == Self::Tech,
            Some(name) => Self::parse(name) == Some(self),
        }
    }

    /// app.bootstrap advertises all registered application handlers to a
    /// technician. The admin gate is applied on execution, not on this list.
    pub fn visible_operations<'a>(self, registered: &[&'a str]) -> Vec<&'a str> {
        let mut names: Vec<_> = registered
            .iter()
            .copied()
            .filter(|op| {
                !op.is_empty() && !host_operation(op) && (self != Self::User || user_operation(op))
            })
            .collect();
        names.sort_unstable();
        names.dedup();
        names
    }

    /// Applies to PilotApplication.Publish only. Host lifecycle events such
    /// as app.beforeClose and app.closeDelayed bypass the application registry.
    pub fn can_publish(self, event: &str) -> bool {
        self != Self::User
            || matches!(
                event,
                "session.changed"
                    | "operation.state"
                    | "relais.agent.progress"
                    | "relais.answer.text"
                    | "assistant.step"
                    | "assistant.view"
                    | "relais.kbza.stored"
                    | "relais.power"
            )
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Profile {
    assigned: Role,
    active: Role,
    choices: &'static [Role],
    can_configure: bool,
}

impl Profile {
    /// Windows resolves the SID-specific policy, workstation policy and
    /// elevation. A missing assignment must not produce a technical profile.
    pub fn from_assignment(
        assignment: Option<(Role, Role, bool)>,
        preferred: Option<&str>,
    ) -> Self {
        let (assigned, initial, can_configure) =
            assignment.unwrap_or((Role::User, Role::User, false));
        let choices = assigned.choices();
        let active = preferred
            .and_then(Role::parse)
            .filter(|role| choices.contains(role))
            .or_else(|| choices.contains(&initial).then_some(initial))
            .unwrap_or_default();
        Self {
            assigned,
            active,
            choices,
            can_configure,
        }
    }

    pub fn active(self) -> Role {
        self.active
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Refusal {
    Unregistered,
    TechnicalProfileRequired,
    AdministratorRequired,
    ProfileUnavailable,
    OutsideAssignment,
    WindowsAdministratorRequired,
    Locked,
    TestMode,
    SitePatchUnavailable,
    SourceUnavailable,
}

/// These are assertions by the host. A cached or imported source never
/// proves access to an online GLPI installation.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Source {
    Unknown,
    Live,
    Cached,
    File,
}

/// Canonical site IDs from ObjectIdentity, never raw page URLs. Only set
/// library_installation for an available, verified RelaisLibraryContext.
#[derive(Clone, Copy)]
pub struct Portal<'a> {
    pub installation: &'a str,
    pub library_installation: Option<&'a str>,
    pub support_identity: Option<&'a str>,
}

#[derive(Clone, Copy)]
pub struct Session<'a> {
    pub profile: Profile,
    pub source: Source,
    pub portal: Option<Portal<'a>>,
    pub locked: bool,
    pub test_mode: bool,
    pub historical: bool,
    pub unsaved_site_changes: bool,
}

impl Session<'_> {
    /// RelaisOnline. The browser proves an end user's support identity.
    /// Selecting a name in the UI is never evidence of that identity.
    pub fn relais_online(&self) -> bool {
        let Some(portal) = self.portal else {
            return false;
        };
        self.source == Source::Live
            && !self.locked
            && !self.test_mode
            && !self.historical
            && !portal.installation.trim().is_empty()
            && portal.library_installation == Some(portal.installation)
            && (self.profile.active != Role::User
                || portal
                    .support_identity
                    .is_some_and(|id| !id.trim().is_empty()))
    }

    /// Recheck before starting a queued operation. The operator, source or
    /// lock state can change while waiting for the preceding operation.
    pub fn check_operator_operation(&self, registered: &[&str], op: &str) -> Result<(), Refusal> {
        if op.is_empty() || host_operation(op) || !registered.contains(&op) {
            return Err(Refusal::Unregistered);
        }
        let role = self.profile.active;
        if role == Role::User && !user_operation(op) {
            return Err(Refusal::TechnicalProfileRequired);
        }
        if op.starts_with("admin.") && role != Role::Admin {
            return Err(Refusal::AdministratorRequired);
        }
        if self.locked
            && (op.starts_with("relais.memory.")
                || matches!(
                    op,
                    "assistant.ask"
                        | "relais.agent.ask"
                        | "library.relais.ask"
                        | "library.relais.action.prepare"
                ))
        {
            return Err(Refusal::Locked);
        }
        if matches!(op, "profile.select" | "profile.configure") {
            if self.locked || self.test_mode {
                return Err(Refusal::ProfileUnavailable);
            }
            if op == "profile.configure" && !self.profile.can_configure {
                return Err(Refusal::WindowsAdministratorRequired);
            }
        }
        let sites = matches!(
            op,
            "update.sites.preview"
                | "update.sites.page"
                | "update.sites.apply"
                | "admin.sites.export"
        );
        if self.test_mode
            && (sites || op.starts_with("update.shared.") || op == "admin.postgres.prepare")
        {
            return Err(Refusal::TestMode);
        }
        if sites && (self.historical || self.unsaved_site_changes) {
            return Err(Refusal::SitePatchUnavailable);
        }
        if matches!(
            op,
            "relais.agent.ask" | "relais.ticket.create.prepare" | "relais.ticket.create.confirm"
        ) && !self.relais_online()
        {
            return Err(Refusal::SourceUnavailable);
        }
        if op == "relais.agent.connect"
            && (self.locked
                || self.test_mode
                || self.source == Source::File
                || self
                    .portal
                    .is_none_or(|portal| portal.installation.trim().is_empty()))
        {
            return Err(Refusal::SourceUnavailable);
        }
        self.source.check(op)
    }

    /// Validation for profile.select/profile.configure. A successful configure
    /// still requires Windows to write the setting and return a new assignment.
    pub fn check_profile_change(
        &self,
        registered: &[&str],
        op: &str,
        target: &str,
    ) -> Result<(), Refusal> {
        if !matches!(op, "profile.select" | "profile.configure") {
            return Err(Refusal::ProfileUnavailable);
        }
        self.check_operator_operation(registered, op)?;
        let target = Role::parse(target).ok_or(Refusal::ProfileUnavailable)?;
        if op == "profile.select" && !self.profile.choices.contains(&target) {
            return Err(Refusal::OutsideAssignment);
        }
        Ok(())
    }
}

impl Source {
    /// EnsureSourceOperationAllowed / EnsureCachedSourceOperationAllowed.
    /// Unknown sources get the intersection of the offline restrictions.
    fn check(self, op: &str) -> Result<(), Refusal> {
        if self == Self::Live {
            return Ok(());
        }
        let file = self != Self::Cached;
        let cached = self != Self::File;
        if op.starts_with("workplace.ticket.") {
            if matches!(op, "workplace.ticket.list" | "workplace.ticket.close")
                || !file
                    && matches!(
                        op,
                        "workplace.ticket.compare"
                            | "workplace.ticket.open"
                            | "workplace.ticket.section"
                            | "workplace.ticket.cell"
                            | "workplace.ticket.position"
                            | "workplace.ticket.search"
                            | "workplace.ticket.insights"
                            | "workplace.ticket.links"
                            | "workplace.ticket.intelligence"
                            | "workplace.ticket.recurrence"
                            | "workplace.ticket.handover"
                    )
            {
                return Ok(());
            }
            return Err(Refusal::SourceUnavailable);
        }
        if op.starts_with("workplace.actions.") && op != "workplace.actions.invalidate"
            || op.starts_with("workplace.enrichment.")
            || matches!(
                op,
                "library.capture"
                    | "library.open"
                    | "workplace.queue.add"
                    | "workplace.document.download"
            )
            || file
                && matches!(
                    op,
                    "library.ticket" | "library.reference" | "library.resolution"
                )
            || cached
                && matches!(
                    op,
                    "workplace.relation.open"
                        | "library.collection.preview"
                        | "library.collection.settings"
                        | "terrain.tours.route"
                        | "terrain.tours.weather"
                )
        {
            return Err(Refusal::SourceUnavailable);
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    fn session(role: Role) -> Session<'static> {
        Session {
            profile: Profile::from_assignment(Some((role, role, false)), None),
            source: Source::Live,
            portal: Some(Portal {
                installation: "site-a",
                library_installation: Some("site-a"),
                support_identity: Some("proved"),
            }),
            locked: false,
            test_mode: false,
            historical: false,
            unsaved_site_changes: false,
        }
    }

    fn check(session: &Session, op: &str) -> Result<(), Refusal> {
        let registered: Vec<_> = include_str!("../parity/operations.txt").lines().collect();
        assert!(registered.contains(&op), "missing reference: {op}");
        session.check_operator_operation(&registered, op)
    }

    #[test]
    fn exact_requester_operations_match_the_csharp_registration_filter() {
        let reference =
            include_str!("../../src/GlpiPilot/Runtime/PilotApplication.OperatorProfile.cs");
        let body = reference
            .split_once("bool UserOperation(string name)")
            .unwrap()
            .1
            .split_once(';')
            .unwrap()
            .0;
        let expected: Vec<_> = body.split('"').skip(1).step_by(2).collect();
        assert_eq!(USER_OPERATIONS, expected);
        let registered: Vec<_> = include_str!("../parity/operations.txt").lines().collect();
        let visible = Role::User.visible_operations(&registered);
        assert_eq!(visible.len(), expected.len());
        assert!(visible.iter().all(|op| expected.contains(op)));
        assert_eq!(
            Role::User.visible_operations(&["session.get", "records.list", "app.ready"]),
            ["session.get"]
        );
        assert!(Role::Admin.visible_operations(&[]).is_empty());
        for role in [Role::Admin, Role::Tech, Role::User] {
            assert_eq!(
                session(role).check_operator_operation(&[], "assistant.ask"),
                Err(Refusal::Unregistered)
            );
            assert_eq!(
                check(&session(role), "app.closeReady"),
                Err(Refusal::Unregistered)
            );
        }
    }

    #[test]
    fn requester_cannot_reach_technical_handlers_or_events() {
        let mut current = session(Role::Tech);
        assert!(check(&current, "records.list").is_ok());
        current.profile = session(Role::User).profile;
        for op in [
            "records.list",
            "relais.chat.save",
            "relais.memory.export",
            "admin.sites.export",
            "library.relais.ask",
        ] {
            assert_eq!(check(&current, op), Err(Refusal::TechnicalProfileRequired));
        }
        assert!(check(&current, "assistant.ask").is_ok());
        current.locked = true;
        assert_eq!(check(&current, "assistant.ask"), Err(Refusal::Locked));
        assert!(check(&current, "operations.cancel").is_ok());
        for event in ["assistant.thought", "library.changed", "operation.log"] {
            assert!(!Role::User.can_publish(event));
        }
        assert!(Role::User.can_publish("assistant.view"));
        assert!(Role::User.can_publish("relais.answer.text"));
        assert!(!user_operation("Assistant.ask"));
    }

    #[test]
    fn deployment_ceiling_and_windows_elevation_are_independent() {
        let missing = Profile::from_assignment(None, Some("admin"));
        assert_eq!(
            serde_json::to_value(missing).unwrap(),
            json!({
                "assigned":"user","active":"user","choices":["user"],"canConfigure":false
            })
        );
        let roles = ["profile.select", "profile.configure"];
        let mut current = session(Role::Tech);
        current.profile =
            Profile::from_assignment(Some((Role::Tech, Role::Tech, false)), Some("admin"));
        assert_eq!(current.profile.active(), Role::Tech);
        assert_eq!(
            current.check_profile_change(&roles, "profile.select", "admin"),
            Err(Refusal::OutsideAssignment)
        );
        assert_eq!(
            current.check_profile_change(&roles, "profile.select", "ADMIN"),
            Err(Refusal::ProfileUnavailable)
        );
        assert_eq!(
            check(&session(Role::Admin), "profile.configure"),
            Err(Refusal::WindowsAdministratorRequired)
        );
        current.profile =
            Profile::from_assignment(Some((Role::Admin, Role::Tech, true)), Some("user"));
        assert_eq!(current.profile.active(), Role::User);
        assert!(
            current
                .check_profile_change(&roles, "profile.configure", "tech")
                .is_ok()
        );
        assert!(
            current
                .check_profile_change(&roles, "profile.select", "admin")
                .is_ok()
        );
        current.test_mode = true;
        assert_eq!(
            current.check_profile_change(&roles, "profile.select", "admin"),
            Err(Refusal::ProfileUnavailable)
        );
    }

    #[test]
    fn requester_mode_narrows_access_and_stale_audiences_are_refused() {
        assert!(Role::User.published_only("tech"));
        for role in [Role::Tech, Role::Admin] {
            assert!(role.published_only("requester"));
            assert!(!role.published_only(""));
        }
        assert!(Role::Tech.matches_audience(Some("it")));
        assert!(!Role::Admin.matches_audience(Some("it")));
        assert!(!Role::User.matches_audience(Some("tech")));
        assert!(!Role::User.matches_audience(Some("unknown")));
    }

    #[test]
    fn site_patch_visibility_and_execution_are_different() {
        let mut tech = session(Role::Tech);
        assert_eq!(
            Role::Tech.visible_operations(&["admin.sites.export"]),
            ["admin.sites.export"]
        );
        assert_eq!(
            check(&tech, "admin.sites.export"),
            Err(Refusal::AdministratorRequired)
        );
        assert!(check(&session(Role::Admin), "admin.sites.export").is_ok());
        assert!(check(&tech, "update.sites.preview").is_ok());
        tech.unsaved_site_changes = true;
        assert_eq!(
            check(&tech, "update.sites.apply"),
            Err(Refusal::SitePatchUnavailable)
        );
        tech.unsaved_site_changes = false;
        tech.historical = true;
        assert_eq!(
            check(&tech, "update.sites.page"),
            Err(Refusal::SitePatchUnavailable)
        );
        tech.test_mode = true;
        assert_eq!(check(&tech, "update.sites.preview"), Err(Refusal::TestMode));
    }

    #[test]
    fn missing_mismatched_or_unproven_installations_cannot_supply_a_live_chat() {
        let mut current = session(Role::User);
        assert!(current.relais_online());
        current.portal.as_mut().unwrap().support_identity = None;
        assert_eq!(
            check(&current, "relais.agent.ask"),
            Err(Refusal::SourceUnavailable)
        );
        assert!(check(&current, "relais.agent.connect").is_ok());
        current.profile = session(Role::Tech).profile;
        assert!(current.relais_online());
        for library in [None, Some("site-b")] {
            current.portal.as_mut().unwrap().library_installation = library;
            assert_eq!(
                check(&current, "relais.ticket.create.prepare"),
                Err(Refusal::SourceUnavailable)
            );
            assert!(!current.relais_online());
        }
        current.portal = None;
        assert_eq!(
            check(&current, "relais.agent.connect"),
            Err(Refusal::SourceUnavailable)
        );
        assert_eq!(
            check(&current, "relais.ticket.create.confirm"),
            Err(Refusal::SourceUnavailable)
        );
        assert!(check(&current, "relais.ticket.create.cancel").is_ok());
    }

    #[test]
    fn cached_tickets_allow_only_local_actions_and_files_have_no_ticket_detail() {
        let mut current = session(Role::Tech);
        for source in [Source::Unknown, Source::File, Source::Cached] {
            current.source = source;
            assert!(!current.relais_online());
            for op in [
                "workplace.ticket.read",
                "workplace.actions.confirm",
                "workplace.enrichment.run",
                "library.capture",
            ] {
                assert_eq!(check(&current, op), Err(Refusal::SourceUnavailable));
            }
            assert!(check(&current, "workplace.ticket.list").is_ok());
            assert!(check(&current, "workplace.actions.invalidate").is_ok());
            assert_eq!(
                check(&current, "workplace.ticket.open").is_ok(),
                source == Source::Cached
            );
            assert_eq!(
                check(&current, "library.ticket").is_ok(),
                source == Source::Cached
            );
        }
    }
}
