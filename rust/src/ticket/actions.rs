//! TicketActionService and the preview lifecycle. The host supplies verified
//! same-installation DOM facts, never cookies or hidden authentication fields.
//! This module does not submit forms or grant an operator profile.
use crate::permissions::Role;
use std::time::{Duration, Instant};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Kind {
    Assignment,
    Status,
    Priority,
    Followup,
    Task,
    Solution,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Visibility {
    Requester,
    Private,
    Unknown,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Refusal {
    Unavailable,
    Unresolved,
    Target,
    Value,
    Ambiguous,
    Unchanged,
    Expired,
    Changed,
    Cancelled,
    Receipt,
}

impl Kind {
    pub fn choices(self) -> bool {
        matches!(self, Self::Assignment | Self::Status | Self::Priority)
    }
    pub fn operation(self) -> &'static str {
        match self {
            Self::Assignment => "Affectation GLPI",
            Self::Task => "Ajouter une tâche GLPI",
            Self::Status => "Modifier le statut GLPI",
            Self::Priority => "Modifier la priorité GLPI",
            Self::Solution => "Ajouter une solution GLPI",
            Self::Followup => "Ajouter un suivi GLPI",
        }
    }
    pub fn audience(self, visibility: Visibility) -> &'static str {
        if self.choices() {
            return "";
        }
        if self == Self::Solution || visibility == Visibility::Requester {
            return "Visible par le demandeur";
        }
        if visibility == Visibility::Private {
            "Privé : le demandeur ne verra pas ce message"
        } else {
            "GLPI n’indique pas qui verra ce message : écrivez-le comme si le demandeur allait le lire"
        }
    }
    pub fn effect(self, visibility: Visibility) -> &'static str {
        match self {
            Self::Solution => {
                "Le ticket passera à Résolu, ou à Clos si GLPI est réglé ainsi. GLPI peut envoyer un courriel au demandeur."
            }
            Self::Assignment => "GLPI peut envoyer un courriel à la personne affectée.",
            Self::Status | Self::Priority => {
                "GLPI peut envoyer un courriel aux personnes du ticket."
            }
            _ if visibility == Visibility::Private => {
                "GLPI peut envoyer un courriel aux techniciens du ticket."
            }
            _ => "GLPI peut envoyer un courriel au demandeur.",
        }
    }
    pub fn value(self, raw: &str) -> Result<String, Refusal> {
        let text = raw.trim().replace("\r\n", "\n");
        if text.is_empty()
            || text.encode_utf16().count() > 20000
            || text
                .chars()
                .any(|c| c.is_control() && !matches!(c, '\n' | '\r' | '\t'))
            || self.choices()
                && (!text.bytes().all(|b| b.is_ascii_digit()) || text.bytes().all(|b| b == b'0'))
        {
            return Err(Refusal::Value);
        }
        Ok(text)
    }
    fn matches(self, path: &str, field: &str, button: &str) -> bool {
        let actor = matches!(
            field,
            "users_id" | "groups_id" | "_users_id_assign" | "_groups_id_assign"
        );
        match (self, path) {
            (Self::Assignment, "ticket.form.php") => actor && button == "update",
            (Self::Assignment, "ticket_user.form.php" | "ticket_group.form.php") => {
                actor && matches!(button, "add" | "update" | "_add")
            }
            (Self::Status, "ticket.form.php") => field == "status" && button == "update",
            (Self::Priority, "ticket.form.php") => field == "priority" && button == "update",
            (Self::Task, "tickettask.form.php") | (Self::Followup, "itilfollowup.form.php") => {
                field == "content" && matches!(button, "add" | "_add")
            }
            (Self::Solution, "itilsolution.form.php") => field == "content" && button == "add",
            _ => false,
        }
    }
}

/// The trusted browser owns this binding. Change revision on login, profile
/// switch, cancellation or page replacement, even for the same visible URL.
#[derive(Clone, PartialEq, Eq)]
pub struct Binding {
    pub installation: String,
    pub ticket: u64,
    pub revision: u64,
    pub frame: u64,
    pub role: Role,
    pub live: bool,
    pub locked: bool,
    pub unresolved: bool,
}

#[derive(Clone, PartialEq, Eq)]
pub struct Form {
    pub kind: Kind,
    pub target: String,
    pub field: String,
    pub button: String,
    pub current: String,
    pub choices: Vec<(String, String)>,
    pub visibility: Visibility,
    /// Fingerprints calculated by the host over structure and business fields.
    pub structure: [u8; 32],
    pub snapshot: [u8; 32],
}
impl Form {
    pub fn check(&self, binding: &Binding) -> Result<(), Refusal> {
        if binding.unresolved {
            return Err(Refusal::Unresolved);
        }
        if !binding.live || binding.locked || binding.role == Role::User || binding.ticket == 0 {
            return Err(Refusal::Unavailable);
        }
        let root = &binding.installation;
        if !root.starts_with("https://")
            || !root.ends_with('/')
            || root.len() <= 8
            || root.contains(['?', '#', '@', '\\'])
            || root.chars().any(|c| c.is_control() || c.is_whitespace())
        {
            return Err(Refusal::Target);
        }
        let action = self
            .target
            .strip_prefix(root)
            .and_then(|v| v.strip_prefix("front/"))
            .ok_or(Refusal::Target)?;
        let file = match action.split_once('?') {
            None => action,
            Some(("ticket.form.php", arg)) if arg == format!("id={}", binding.ticket) => {
                "ticket.form.php"
            }
            _ => return Err(Refusal::Target),
        };
        if !self.kind.matches(file, &self.field, &self.button) {
            return Err(Refusal::Target);
        }
        Ok(())
    }
}

pub struct Preview {
    binding: Binding,
    form: Form,
    expires: Instant,
    value: String,
    reference: String,
    before: String,
    after: String,
}
impl Preview {
    /// Only call with the forms matching one inspected adapter. Each request
    /// uses a fresh host-generated visible receipt reference (12 hex digits).
    pub fn prepare(
        binding: &Binding,
        forms: &[Form],
        raw: &str,
        reference: &str,
        now: Instant,
    ) -> Result<Self, Refusal> {
        let [form] = forms else {
            return Err(Refusal::Ambiguous);
        };
        form.check(binding)?;
        if reference.len() != 12 || !reference.bytes().all(|b| b.is_ascii_hexdigit()) {
            return Err(Refusal::Receipt);
        }
        let mut value = form.kind.value(raw)?;
        let mut before = form.current.clone();
        let after = if form.kind.choices() {
            let mut candidates = form.choices.iter().filter(|(id, _)| id == &value);
            let (_, label) = candidates.next().ok_or(Refusal::Value)?;
            if candidates.next().is_some() {
                return Err(Refusal::Ambiguous);
            }
            if form.kind != Kind::Assignment && value == form.current {
                return Err(Refusal::Unchanged);
            }
            if let Some((_, label)) = form.choices.iter().find(|(id, _)| id == &form.current) {
                before = label.clone()
            }
            format!("{label} (identifiant {value})")
        } else {
            value.push_str(&format!("\n\n[Référence GLPI Pilot : {reference}]"));
            value.clone()
        };
        if before.is_empty() {
            before = "(vide)".into()
        }
        Ok(Self {
            binding: binding.clone(),
            form: form.clone(),
            expires: now + Duration::from_secs(120),
            value,
            reference: reference.into(),
            before,
            after,
        })
    }
    pub fn summary(&self) -> [&str; 5] {
        let kind = self.form.kind;
        [
            kind.operation(),
            &self.before,
            &self.after,
            kind.audience(self.form.visibility),
            kind.effect(self.form.visibility),
        ]
    }

    /// Consuming the preview makes retries impossible. A failed or uncertain
    /// persistence step must never reach the submission callback.
    pub fn confirm<T>(
        self,
        confirmed: bool,
        mut observe: impl FnMut() -> Option<(Binding, Vec<Form>)>,
        now: impl Fn() -> Instant,
        record_intent: impl FnOnce(&Binding, &str) -> bool,
        submit: impl FnOnce(&Form, &str) -> T,
    ) -> Result<T, Refusal> {
        if !confirmed {
            return Err(Refusal::Cancelled);
        }
        if now() >= self.expires {
            return Err(Refusal::Expired);
        }
        // A durable write can yield to another window or change the session.
        // Reobserve the exact frame before recording intent and again afterwards.
        let mut revalidate = || {
            let (binding, forms) = observe().ok_or(Refusal::Unavailable)?;
            let [form] = forms.as_slice() else {
                return Err(Refusal::Ambiguous);
            };
            form.check(&binding)?;
            if binding != self.binding || form != &self.form {
                return Err(Refusal::Changed);
            }
            if now() >= self.expires {
                return Err(Refusal::Expired);
            }
            Ok(())
        };
        revalidate()?;
        if !record_intent(&self.binding, &self.reference) {
            return Err(Refusal::Receipt);
        }
        revalidate()?;
        Ok(submit(&self.form, &self.value))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn context() -> Binding {
        Binding {
            installation: "https://one.example/glpi/".into(),
            ticket: 42,
            revision: 1,
            frame: 2,
            role: Role::Tech,
            live: true,
            locked: false,
            unresolved: false,
        }
    }
    fn form(kind: Kind, file: &str, field: &str, button: &str) -> Form {
        Form {
            kind,
            target: format!("https://one.example/glpi/front/{file}"),
            field: field.into(),
            button: button.into(),
            current: "1".into(),
            choices: vec![
                ("1".into(), "Nouveau".into()),
                ("2".into(), "En cours".into()),
            ],
            structure: [1; 32],
            snapshot: [2; 32],
            visibility: Visibility::Private,
        }
    }
    fn status() -> Form {
        form(Kind::Status, "ticket.form.php?id=42", "status", "update")
    }
    const REFERENCE: &str = "123456789abc";
    #[test]
    fn all_six_forms_are_bound_to_their_own_targets() {
        let mut forms = vec![
            form(Kind::Assignment, "ticket_user.form.php", "users_id", "add"),
            status(),
            form(Kind::Priority, "ticket.form.php", "priority", "update"),
            form(Kind::Followup, "itilfollowup.form.php", "content", "add"),
            form(Kind::Task, "tickettask.form.php", "content", "_add"),
            form(Kind::Solution, "itilsolution.form.php", "content", "add"),
        ];
        for f in &mut forms {
            assert_eq!(f.check(&context()), Ok(()));
            let original = f.target.clone();
            for wrong in [
                original.replace("one.example", "two.example"),
                original.replace("/glpi/", "/glpi2/"),
                format!("{original}?id=43"),
                original.replace("front/", "front/../front/"),
            ] {
                f.target = wrong;
                assert_eq!(f.check(&context()), Err(Refusal::Target))
            }
            f.target = original;
            f.button = "delete".into();
            assert_eq!(f.check(&context()), Err(Refusal::Target));
        }
    }
    // Generated from TicketActionService.Operation, Audience and Effect
    // using the six kinds and three visibility strings in this exact order.
    #[test]
    fn wording_matches_the_eighteen_windows_reference_cases() {
        let expected: Vec<[String; 3]> =
            serde_json::from_str(include_str!("../../parity/actions.json")).unwrap();
        let mut actual = vec![];
        for kind in [
            Kind::Assignment,
            Kind::Status,
            Kind::Priority,
            Kind::Followup,
            Kind::Task,
            Kind::Solution,
        ] {
            for visibility in [
                Visibility::Requester,
                Visibility::Private,
                Visibility::Unknown,
            ] {
                actual.push([
                    kind.operation(),
                    kind.audience(visibility),
                    kind.effect(visibility),
                ]);
            }
        }
        assert_eq!(actual, expected);
    }
    #[test]
    fn audience_and_effect_are_not_inferred_from_message_text() {
        assert_eq!(Kind::Status.audience(Visibility::Requester), "");
        assert!(
            Kind::Task
                .audience(Visibility::Private)
                .starts_with("Privé")
        );
        assert!(
            Kind::Followup
                .audience(Visibility::Unknown)
                .contains("comme si")
        );
        assert_eq!(
            Kind::Solution.audience(Visibility::Private),
            "Visible par le demandeur"
        );
        assert!(
            Kind::Solution
                .effect(Visibility::Private)
                .contains("Résolu")
        );
    }
    #[test]
    fn values_use_utf16_limit_and_choice_membership() {
        for value in ["0", "00", "javascript:alert(1)", "-1", "1.2", "١"] {
            assert_eq!(Kind::Assignment.value(value), Err(Refusal::Value))
        }
        assert!(Kind::Task.value(&"😀".repeat(10000)).is_ok());
        assert!(Kind::Task.value(&"😀".repeat(10001)).is_err());
        let now = Instant::now();
        for v in ["1", "3"] {
            assert!(Preview::prepare(&context(), &[status()], v, REFERENCE, now).is_err())
        }
        let mut f = status();
        f.choices.push(("2".into(), "Autre".into()));
        assert!(Preview::prepare(&context(), &[f], "2", REFERENCE, now).is_err());
    }
    #[test]
    fn confirmation_is_bound_to_fresh_state_and_a_durable_receipt() {
        let start = Instant::now();
        for case in 0..15 {
            let preview = Preview::prepare(&context(), &[status()], "2", REFERENCE, start).unwrap();
            assert_eq!(preview.summary()[2], "En cours (identifiant 2)");
            let mut current = context();
            let mut f = status();
            match case {
                0 => current.ticket += 1,
                1 => current.revision += 1,
                2 => current.role = Role::User,
                3 => current.unresolved = true,
                4 => current.locked = true,
                5 => current.frame += 1,
                6 => f.snapshot[0] += 1,
                7 => f.structure[0] += 1,
                8 => f.visibility = Visibility::Requester,
                9 => f.choices.clear(),
                10 => current.live = false,
                11 => current.installation.push_str("else/"),
                _ => (),
            }
            let now = if case == 12 {
                start + Duration::from_secs(120)
            } else {
                start
            };
            assert!(
                preview
                    .confirm(
                        case != 13,
                        || Some((current.clone(), vec![f.clone()])),
                        || now,
                        |_, _| case != 14,
                        |_, _| panic!("send")
                    )
                    .is_err()
            );
        }
    }
    #[test]
    fn page_switch_during_journal_write_prevents_dispatch() {
        let revision = std::cell::Cell::new(1);
        let preview =
            Preview::prepare(&context(), &[status()], "2", REFERENCE, Instant::now()).unwrap();
        let decision = preview.confirm(
            true,
            || {
                Some((
                    Binding {
                        revision: revision.get(),
                        ..context()
                    },
                    vec![status()],
                ))
            },
            Instant::now,
            |_, _| {
                revision.set(2);
                true
            },
            |_, _| panic!("send"),
        );
        assert_eq!(decision, Err(Refusal::Changed));
    }
    #[test]
    fn expiry_during_journal_write_prevents_dispatch() {
        let now = std::cell::Cell::new(Instant::now());
        let preview = Preview::prepare(&context(), &[status()], "2", REFERENCE, now.get()).unwrap();
        assert_eq!(
            preview.confirm(
                true,
                || Some((context(), vec![status()])),
                || now.get(),
                |_, _| {
                    now.set(now.get() + Duration::from_secs(121));
                    true
                },
                |_, _| panic!("send")
            ),
            Err(Refusal::Expired)
        );
    }
    #[test]
    fn text_reference_matches_preview_and_journal_before_one_dispatch() {
        let f = form(Kind::Followup, "itilfollowup.form.php", "content", "add");
        let preview = Preview::prepare(
            &context(),
            std::slice::from_ref(&f),
            "  Un\r\nDeux  ",
            REFERENCE,
            Instant::now(),
        )
        .unwrap();
        let expected = preview.summary()[2].to_string();
        let journal = std::cell::Cell::new(false);
        let sent = preview
            .confirm(
                true,
                || Some((context(), vec![f.clone()])),
                Instant::now,
                |b, id| {
                    journal.set(b.ticket == 42 && id == REFERENCE);
                    journal.get()
                },
                |_, text| {
                    assert!(journal.get());
                    text.to_string()
                },
            )
            .unwrap();
        assert_eq!(sent, expected);
        assert!(sent.starts_with("Un\nDeux\n\n") && sent.contains(REFERENCE))
    }
}
