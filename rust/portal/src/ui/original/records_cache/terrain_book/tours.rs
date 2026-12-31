//! Windows tour commands. A selection belongs to a loaded observation.
//! A saved tour or a recoverable draft has its own identity and baseline.
use super::*;
use std::collections::BTreeSet;
use std::path::Path;
mod adjust;
mod allocate;
mod briefing;
mod calendar;
mod capacity;
pub(in crate::ui::original) use calendar::Scheduled;
mod document;
pub(super) mod grouping;
mod impacts;
mod journal;
mod map;
mod providers;
mod requests;
mod schedule;
mod transition;
pub(super) use transition::Permit;
mod source;
#[cfg(test)]
mod tests;
use document::{header, validate_tour};
use source::Source;
#[derive(Clone, Default)]
struct Session {
    basket: BTreeSet<usize>,
    observed: Option<(u64, String)>,
    draft: Option<Value>,
    version: u64,
    dirty: bool,
    loaded: bool,
    recovered: Option<String>,
    kept: Option<String>,
    base: Option<String>,
}
#[derive(Default)]
pub(super) struct Tours {
    session: Session,
    exercise: journal::Register,
    grouping: grouping::Projection,
    maps: map::Maps,
    job: Option<requests::Job>,
}
#[derive(Clone, Copy)]
pub(super) struct Access<'a> {
    pub root: Option<&'a Path>,
    pub prefs: Option<&'a crate::harvest::dispatch::Book>,
    pub source: &'a str,
    pub search: Option<&'a BTreeSet<usize>>,
}
pub(super) struct Reply {
    pending: Option<transition::Review>,
    proposal: Option<Scheduled>,
    pub value: Value,
    pub changed: Option<Value>,
}
fn revision(ctx: &Context<'_>, a: &Value) -> Local<()> {
    if a["revision"] != ctx.revision {
        return Err("Le relevé a changé. Actualisez cet écran avant de poursuivre.");
    }
    Ok(())
}
impl Session {
    fn replace(&mut self, new: Option<Value>, dirty: bool) -> Local<()> {
        self.version = self.version.checked_add(1).ok_or(PROFILE)?;
        self.dirty = dirty;
        self.draft = new;
        if !dirty {
            self.recovered = None;
        }
        Ok(())
    }
    fn state(&self, ctx: &Context<'_>) -> Value {
        json!({"revision":ctx.revision,"draftVersion":self.version,"dirty":self.dirty,"recoveredAt":self.recovered,
       "selected":self.basket.len(),"draft":self.draft.as_ref().map(header),"loaded":ctx.file.is_some(),"historical":ctx.historical})
    }
    fn checked(&self, a: &Value) -> Local<Value> {
        let tour = self
            .draft
            .as_ref()
            .ok_or("Créez une tournée depuis le panier ou ouvrez une tournée enregistrée.")?;
        if a["draftVersion"] != self.version {
            return Err("La tournée a changé. Rechargez son planning avant de poursuivre.");
        }
        Ok(tour.clone())
    }
}
fn list(
    ctx: &Context<'_>,
    store: &journal::Register,
    access: &Access<'_>,
    a: &Value,
) -> Local<Value> {
    let (offset, limit) = page(a)?;
    let term = text(a, "search", 120)?;
    let state = text(a, "state", 20)?;
    let date = text(a, "date", 10)?;
    if !matches!(state, "" | "draft" | "ready" | "done") {
        return Err("État de tournée inconnu.");
    }
    if !date.is_empty() {
        document::day(date)?;
    }
    let mut ids = BTreeSet::new();
    if let Some(selected) = access.search {
        let file = ctx.file.ok_or(source::MISSING)?;
        let fields = file.mapping.indices(native(file)?);
        let col = fields.get("id").ok_or(source::MISSING)?;
        for &i in selected {
            if let Some(id) = file.table.rows().get(i).and_then(|r| r.get(*col)) {
                ids.insert(id.trim());
            }
        }
    }
    let mut matching = Vec::new();
    for t in &store.saved {
        if !state.is_empty() && t["state"] != state || !corrections::contains_ci(s(t, "name"), term)
        {
            continue;
        }
        if !date.is_empty()
            && t["date"] != date
            && !rows(t, "stops")?.iter().any(|stop| stop["date"] == date)
        {
            continue;
        }
        if access.search.is_some()
            && (t["sourceKey"] != access.source
                || !rows(t, "tickets")?
                    .iter()
                    .any(|r| ids.contains(s(r, "ticketId"))))
        {
            continue;
        }
        matching.push(t);
    }
    matching.sort_by(|l, r| {
        s(r, "date")
            .cmp(s(l, "date"))
            .then_with(|| demo::vues::by_text(s(l, "name"), s(r, "name")))
    });
    Ok(
        json!({"total":matching.len(),"offset":offset,"limit":limit,"items":matching.into_iter().skip(offset).take(limit).map(header).collect::<Vec<_>>()}),
    )
}
impl Book {
    pub(super) fn tour(
        &mut self,
        ctx: &Context<'_>,
        access: Access<'_>,
        op: &str,
        a: &Value,
        guard: impl Fn() -> Local<()>,
    ) -> Local<Reply> {
        self.tour_checked(ctx, access, op, a, guard, None)
    }
    pub(super) fn tour_checked(
        &mut self,
        ctx: &Context<'_>,
        access: Access<'_>,
        op: &str,
        a: &Value,
        guard: impl Fn() -> Local<()>,
        permit: Option<Permit>,
    ) -> Local<Reply> {
        if ctx.role == Role::User {
            return Err(personal::DENIED);
        }
        guard()?;
        let mut next = self.tours.session.clone();
        let stamp = ctx
            .file
            .map(|file| (file.observation_id, access.source.into()));
        if next.observed != stamp {
            next.basket.clear();
            next.observed = stamp;
        }
        let command = op.strip_prefix("terrain.tours.").ok_or(UNAVAILABLE)?;
        let now = team::stamp();
        let key = access.source;
        let mut changed = None;
        let mut proposal = None;
        let mut pending = None;
        let read = || {
            let decisions = if let Some(root) = access.root {
                overrides::Snapshot::open(root)?.load()?
            } else {
                self.test_decisions.clone().unwrap_or_else(overrides::empty)
            };
            Source::read(ctx, key, &decisions)
        };
        let value = journal::transact(access.root, &mut self.tours.exercise, guard, |db| {
            db.restore(&mut next)?;
            if command == "state" {
                return Ok((next.state(ctx), false));
            }
            if command == "list" {
                return Ok((list(ctx, db, &access, a)?, false));
            }
            if command == "point" {
                ctx.file.ok_or(source::MISSING)?;
                return Ok((adjust::point(ctx, text(a, "place", 50)?)?, false));
            }
            if command == "day" {
                return Ok((schedule::op_day(a, &db.saved)?, false));
            }
            if command == "delete" && !flag(a, "confirmed", false)? {
                return Err("Confirmez la suppression de cette tournée locale.");
            }
            revision(ctx, a)?;
            match command {
                "basket" => return Ok((read()?.basket(&next, ctx.revision, a)?, false)),
                "select" => return Ok((source::select(ctx, &mut next, a)?, false)),
                "open" | "create" | "createFromSearch" => {
                    if next.dirty && !flag(a, "discardDraft", false)? {
                        return Err(
                            "Enregistrez la tournée en cours ou confirmez l’abandon de son brouillon avant de changer de tournée.",
                        );
                    }
                    if command == "open" {
                        db.open(&mut next, text(a, "id", 40)?)?;
                    } else {
                        let selected = if command == "createFromSearch" {
                            access.search.ok_or(
                                "Revenez à la recherche de tickets avant de créer cette tournée.",
                            )?
                        } else {
                            &next.basket
                        };
                        let tour = document::create(
                            ctx,
                            &read()?,
                            key,
                            &selected.iter().copied().collect::<Vec<_>>(),
                            a,
                            &now,
                        )?;
                        next.base = None;
                        next.replace(Some(tour), true)?;
                    }
                }
                _ => {
                    let mut tour = next.checked(a)?;
                    if command == "transition" {
                        capacity::refresh(&mut tour, access.prefs)?;
                        let src = read()?;
                        if text(a, "state", 20)? == "ready" {
                            let seal =
                                transition::Review::proposed(ctx, &src, &tour, db, access.prefs)?;
                            if let Some(approval) = permit {
                                seal.check(approval)?
                            } else {
                                pending = Some(seal);
                                proposal = Some(Scheduled::proposed(
                                    ctx,
                                    src,
                                    &db.saved,
                                    tour,
                                    access.prefs,
                                )?);
                                return Ok((Value::Null, false));
                            }
                        }
                        transition::transition(ctx, &src, &mut tour, a, &now)?;
                        changed = Some(json!({"id":tour["id"],"state":tour["state"]}));
                        db.commit(&mut next, tour, &now, false)?;
                        db.keep(&mut next, &now)?;
                        return Ok((next.state(ctx), true));
                    }
                    if command == "allocate" {
                        let source = read()?;
                        let available = capacity::available(a, &tour, &source, access.prefs)?;
                        let (updated, assigned, unassigned) =
                            allocate::distribute(ctx, &source, &tour, &available, &now)?;
                        next.replace(Some(updated), true)?;
                        db.keep(&mut next, &now)?;
                        return Ok((
                            json!({"state":next.state(ctx),"assignedStops":assigned,"unassigned":unassigned,
                            "unknownCapacity":available.iter().filter(|v|v["capacityMinutes"].is_null()).count(),
                            "method":"Proposition heuristique : échéances, charge et territoires déclarés. Les absences, compétences, présences, budgets par demi-journée et étapes verrouillées restent des contraintes."}),
                            true,
                        ));
                    }
                    if command == "capacity" {
                        return Ok((
                            capacity::capacity(ctx, a, &tour, &read()?, access.prefs)?,
                            false,
                        ));
                    }
                    if matches!(
                        command,
                        "stops" | "calculate" | "compare" | "delay" | "save"
                    ) {
                        let before = tour["availability"].clone();
                        capacity::refresh(&mut tour, access.prefs)?;
                        if command == "save" && before != tour["availability"] {
                            document::edited(
                                &mut tour,
                                &now,
                                "Les disponibilités déclarées ont changé depuis la validation",
                            )?;
                        }
                    }
                    match command {
                        "compare" => {
                            return Ok((
                                adjust::compare(ctx, &tour, a, &db.saved, &read()?, access.prefs)?,
                                false,
                            ));
                        }
                        "move" | "stopEdit" | "proximity" | "rebuild" => {
                            let reason = match command {
                                "move" => {
                                    adjust::move_stop(&mut tour, a)?;
                                    "Ordre des étapes modifié"
                                }
                                "stopEdit" => {
                                    adjust::edit(&mut tour, a)?;
                                    "Modification du planning après validation"
                                }
                                "proximity" => {
                                    ctx.file.ok_or(source::MISSING)?;
                                    adjust::proximity(ctx, &mut tour)?;
                                    "Ordre indicatif recalculé"
                                }
                                _ => {
                                    adjust::rebuild(ctx, &read()?, key, &mut tour, a, &now)?;
                                    "Panier actualisé depuis le relevé"
                                }
                            };
                            document::edited(&mut tour, &now, reason)?;
                            next.replace(Some(tour), true)?;
                        }
                        "edit" => {
                            document::edit(&mut tour, a, &now)?;
                            next.replace(Some(tour), true)?;
                        }
                        "duplicate" => {
                            document::duplicate(&mut tour, a, &now)?;
                            next.base = None;
                            next.replace(Some(tour), true)?;
                        }
                        "save" | "delete" => {
                            let remove = command == "delete";
                            changed = Some(if remove {
                                json!({"id":tour["id"],"deleted":true})
                            } else {
                                json!({"id":tour["id"],"state":tour["state"]})
                            });
                            db.commit(&mut next, tour, &now, remove)?;
                        }
                        "stops" | "calculate" | "reconciliation" | "delay" => {
                            let src = read()?;
                            let result = schedule::answer(ctx, op, a, next.version, &tour, &src)?;
                            if command == "calculate" {
                                proposal = Some(Scheduled::proposed(
                                    ctx,
                                    src,
                                    &db.saved,
                                    tour,
                                    access.prefs,
                                )?);
                            }
                            return Ok((result, false));
                        }
                        _ => return Err(UNAVAILABLE),
                    }
                }
            }
            db.keep(&mut next, &now)?;
            Ok((next.state(ctx), true))
        })?;
        self.tours.session = next;
        Ok(Reply {
            pending,
            value,
            changed,
            proposal,
        })
    }
}

impl Reply {
    pub(super) fn review(
        &mut self,
        check: impl FnOnce(&Scheduled) -> Local<Vec<Value>>,
    ) -> Local<()> {
        let Some(proposal) = self.proposal.as_ref() else {
            return Ok(());
        };
        let issues = check(proposal)?;
        let mut seen = BTreeSet::new();
        let warnings = rows(&self.value, "warnings")?
            .iter()
            .filter_map(Value::as_str)
            .chain(
                issues
                    .iter()
                    .filter(|v| matches!(s(v, "severity"), "warning" | "danger"))
                    .map(|v| s(v, "message")),
            )
            .filter(|v| seen.insert(*v))
            .collect::<Vec<_>>();
        let count = warnings.len();
        self.value["warnings"] = json!(warnings.into_iter().take(100).collect::<Vec<_>>());
        self.value["warningCount"] = json!(count);
        self.value["calendarConflictFingerprint"] = json!(
            demo::diary::live::schedule::changes::review::fingerprint(&issues)?
        );
        self.value["calendarIssues"] = Value::Array(issues);
        Ok(())
    }
}
