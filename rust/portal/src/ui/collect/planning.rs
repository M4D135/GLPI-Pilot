//! The desktop timer can only repeat a confirmed collection from this window.
//! Every foreground command takes precedence over a future run.
use super::*;
use crate::{
    team::Result,
    workspace::{
        automation::{self, Policy},
        sources,
    },
};

const CANCEL: &str = "Surveillance suspendue. La session, les réglages ou le périmètre ont changé.";
const BUSY: &str = "Attendez la fin de l’échange en cours.";
pub(in crate::ui) struct Watch {
    pub(in crate::ui) due: i64,
    catalog: u64,
    page: u64,
    role: Role,
    policy: Policy,
}
impl Watch {
    fn summary(&self) -> String {
        format!(
            "Planification active dans ce volet • prochaine échéance {}. Toute autre commande suspend la surveillance.",
            crate::schedule::show(self.due)
        )
    }
}
fn catalog(check: bool, role: Role) -> Result<sources::Catalog> {
    if check {
        let mut c = sources::Catalog::default();
        c.automation = Policy::exercise();
        Ok(c)
    } else {
        sources::load(&work::local(false)?, role)
    }
}
impl Session {
    fn finish_recipe(&mut self, b: &Browser, p: Policy) -> Result<String> {
        if self.revision != b.current()
            || !self.confirmed()
            || policy::profile().active() != self.role
            || policy::blocked()
        {
            return Err(CANCEL);
        }
        let scope = self.scope.as_ref().ok_or(CANCEL)?;
        let sample = self.run.sample(self.signal_id, true)?;
        let count = self.run.entries().len();
        let complete = sample.cohort("total").is_ok();
        let key = crate::analytics::scope(b.site.home(), self.role, scope)?;
        let mut report = format!("Recette • extraction terminée • {count} tickets");
        for step in &p.steps {
            if !step.enabled || step.kind == "extract" {
                continue;
            }
            if !step.applies(count, complete) {
                report.push_str(&format!("\r\n{} • condition non remplie", step.kind));
                continue;
            }
            if self.revision != b.current()
                || policy::profile().active() != self.role
                || policy::blocked()
            {
                return Err(CANCEL);
            }
            let result = match step.kind.as_str() {
                "quality" => self
                    .run
                    .records(&mut crate::harvest::records::Settings::new(&key), 67, "")
                    .map(|plan| plan.output),
                "alerts" => {
                    self.board
                        .command(self.role, &sample, 6, "", self.captured / 1000, || {
                            self.revision == b.current()
                                && self.role == policy::profile().active()
                                && !policy::blocked()
                        })
                }
                "archive" => sample.cohort("total").and_then(|_| {
                    self.history.capture_run(
                        &key,
                        self.sequence,
                        self.captured,
                        &self.day,
                        &self.run,
                    )
                }),
                _ => return Err(automation::UNAVAILABLE),
            }?;
            report.push_str(&format!("\r\n\r\n{}\r\n{result}", step.kind));
        }
        Ok(report)
    }
}
impl App {
    pub(in crate::ui) fn plan_tick(&mut self) -> Result<()> {
        let Some(w) = &self.watch else { return Ok(()) };
        let now = automation::now();
        if self.win.selected(PANEL) != COLLECT
            || self.win.selected(OPTION) != 94
            || policy::blocked()
            || w.role != policy::profile().active()
            || self.browser.as_ref().and_then(Browser::current) != Some(w.page)
        {
            return Err(CANCEL);
        }
        if now < w.due
            || self.win.editing()
            || w.policy.quiet(now)?
            || self.started.is_some()
            || self.transfer.is_some()
            || self.sync_job.is_some()
            || !self.check && unsafe { GetForegroundWindow() != self.win.hwnd }
        {
            return Ok(());
        }
        self.start_read(94, true)
    }
    pub(super) fn start_read(&mut self, op: usize, repeat: bool) -> Result<()> {
        if self.sync_job.is_some() || self.transfer.is_some() || self.started.is_some() {
            return Err(BUSY);
        }
        let b = self.browser.as_ref().ok_or(INTERRUPT)?;
        let page = b.current().ok_or(INTERRUPT)?;
        let role = policy::profile().active();
        if role == Role::User || policy::blocked() || self.check && b.site.home() != fixture::HOME {
            return Err(PROFILE);
        }
        let current = catalog(self.check, role)?;
        let settings = &current.automation;
        let limits = current.limits(b.site.home());
        let recipe = op == 93 || op == 94 && settings.use_recipe;
        if recipe {
            settings.executable()?
        }
        if op == 94 {
            if !self.check {
                crate::ui::original::check_watch_recovery(b.site.home())?;
            }
            if !settings.scheduled_extraction {
                return Err(automation::DISABLED);
            }
            if !recipe && settings.run_campaign {
                return Err("Le lancement groupé est indisponible. Aucune collecte lancée.");
            }
            if !self.collection.as_ref().is_some_and(|s| {
                s.role == role
                    && s.confirmed()
                    && s.revision == Some(page)
                    && s.run.step() == Step::Done
                    && !s.tours.dirty()
                    && !s.material.dirty()
            }) {
                return Err(
                    "Terminez d’abord un relevé vérifié dans ce contexte et enregistrez la tournée.",
                );
            }
        }
        if repeat {
            let w = self.watch.as_ref().ok_or(CANCEL)?;
            if w.catalog != current.revision
                || w.page != page
                || w.role != role
                || w.policy != *settings
                || op != 94
            {
                return Err(CANCEL);
            }
        } else {
            let hint = limits.map_or_else(String::new, |v| format!("\n{}", v.describe()));
            let instructions = if op == 56 {
                selection::help(56)
            } else {
                INSTRUCTIONS
            };
            let add = match op {
                93 => format!(
                    "\nLancer la recette maintenant ?\n{}",
                    settings.summary(automation::now())?
                ),
                94 => format!(
                    "\nRépéter cette lecture quand la fenêtre est au premier plan ? Une autre commande suspend la surveillance.\n{}",
                    settings.summary(automation::now())?
                ),
                _ => "\nRelancer la lecture ?".to_string(),
            };
            if !self.check&&!self.win.confirm(&format!("{}\n\n{instructions}{hint}\n{add}\nLes alertes et les relevés mémorisés restent disponibles si le profil, l’entité et les colonnes sont inchangés.",b.site.home())){return Err("Collecte annulée.")}
            if catalog(self.check, role)? != current
                || self.win.selected(PANEL) != COLLECT
                || self.win.selected(OPTION) != op
            {
                return Err(CANCEL);
            }
        }
        if policy::blocked() || role != policy::profile().active() || b.current() != Some(page) {
            return Err(CANCEL);
        }
        if op == 94 && !repeat {
            let w = Watch {
                catalog: current.revision,
                page,
                role,
                policy: settings.clone(),
                due: settings.next(automation::now())?,
            };
            self.win.set(OUTPUT, &w.summary());
            self.win
                .status("Surveillance active dans cette fenêtre. Cliquez pour suspendre.");
            self.win.set(PRIMARY, "Suspendre");
            self.watch = Some(w);
            return Ok(());
        }
        let mut session = Session::new();
        if session.role != role {
            return Err(PROFILE);
        }
        session.limits = limits;
        session.recipe = recipe.then(|| settings.clone());
        if op == 56 {
            session.run.titles_only()
        }
        session.revision = Some(page);
        let journal = operations::Log::open(&work::local(self.check)?, b.site.home(), role)?;
        if policy::blocked() || role != policy::profile().active() || b.current() != Some(page) {
            return Err(CANCEL);
        }
        session.log = Some(journal.start()?);
        if let Some(old) = self.collection.take()
            && old.role == session.role
            && old.revision == session.revision
            && old.run.step() == Step::Done
            && old.confirmed()
        {
            session.board = old.board;
            session.history = old.history;
            session.scope = old.scope;
            session.schema = Some(old.run.schema());
            session.sequence = old.sequence.checked_add(1).ok_or(INTERRUPT)?;
        }
        self.collection = Some(session);
        self.publication = None;
        self.view = None;
        self.generation = None;
        self.plan = None;
        self.win.set(SECOND, "Arrêter");
        self.win.set(OUTPUT, "Préparation de la lecture…");
        self.win
            .status("Lecture en cours. Arrêter ferme la session privée.");
        Ok(())
    }
    pub(super) fn finish_read(&mut self) -> Result<()> {
        let (Some(s), Some(b)) = (&mut self.collection, &self.browser) else {
            return Err(CANCEL);
        };
        let mut output = if let Some(batch) = s.enrichment.take() {
            let key =
                crate::analytics::scope(b.site.home(), s.role, s.scope.as_deref().ok_or(CANCEL)?)?;
            let store =
                crate::workspace::Store::open(&work::local(self.check)?, b.site.home(), s.role)?;
            let check = || {
                if !policy::blocked()
                    && s.role == policy::profile().active()
                    && s.confirmed()
                    && s.revision.is_some()
                    && s.revision == b.current()
                {
                    Ok(())
                } else {
                    Err(CANCEL)
                }
            };
            check()?;
            batch.finish(&store, s.role, &key, check)?
        } else if let Some(p) = s.recipe.take() {
            s.finish_recipe(b, p)?
        } else {
            s.run.status()
        };
        if let Some(w) = &mut self.watch {
            if !s.confirmed()
                || s.role != w.role
                || w.role != policy::profile().active()
                || policy::blocked()
                || self.win.selected(OPTION) != 94
            {
                return Err(CANCEL);
            }
            w.page = s.revision.ok_or(CANCEL)?;
            w.due = w.policy.next(automation::now())?;
            output.push_str(&format!("\r\n\r\n{}", w.summary()));
        }
        self.win.set(OUTPUT, &output);
        Ok(())
    }
}
