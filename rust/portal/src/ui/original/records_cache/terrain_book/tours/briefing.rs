//! Exports and departure checks for the current, validated tour. Only
//! a path returned by the native dialog is used; ICS never resets a sheet.
use super::*;
use marker::Snapshot;
use std::path::PathBuf;
mod marker;
mod print;
const LIMIT: usize = 32 * 1024 * 1024;
const FORMAT: &str = "Format d’export attendu : ICS ou HTML.";
impl Book {
    pub(in crate::ui::original::records_cache::terrain_book) fn briefing(
        &mut self,
        ctx: &Context<'_>,
        access: Access<'_>,
        op: &str,
        a: &Value,
        guard: impl Fn() -> Local<()>,
        dialog: impl FnOnce(&str, &str) -> Local<Option<PathBuf>>,
    ) -> Local<Value> {
        if ctx.role == Role::User {
            return Err(personal::DENIED);
        }
        guard()?;
        revision(ctx, a)?;
        let mut next = self.tours.session.clone();
        let (tour, version, saved, old) =
            journal::transact(access.root, &mut self.tours.exercise, &guard, |db| {
                db.restore(&mut next)?;
                let t = next.checked(a)?;
                let old = if op == "terrain.tours.departure" {
                    access
                        .root
                        .map(|root| Snapshot::load(root, &t))
                        .transpose()?
                        .flatten()
                } else {
                    None
                };
                let saved = db
                    .saved
                    .iter()
                    .find(|r| r["id"] == t["id"] && r["sourceKey"] == t["sourceKey"])
                    .cloned();
                Ok(((t, db.version(), saved, old), false))
            })?;
        let source = || {
            let decisions = if let Some(root) = access.root {
                overrides::Snapshot::open(root)?.load()?
            } else {
                self.test_decisions.clone().unwrap_or_else(overrides::empty)
            };
            Source::read(ctx, access.source, &decisions)
        };
        if op == "terrain.tours.departure" {
            let Some(baseline) = old else {
                return Ok(json!({"missing":true,"sourceExtractedAt":tour["sourceExtractedAt"]}));
            };
            let current = ctx.file.map(|_| source()).transpose()?;
            let matching = current
                .as_ref()
                .map(|src| schedule::reconcile(&tour, &src.rows, &src.info))
                .unwrap_or_default();
            let known = current
                .as_ref()
                .is_some_and(|src| src.info["sourceKey"] == tour["sourceKey"]);
            let now = Snapshot::build(
                ctx,
                &tour,
                current.as_ref(),
                &matching,
                saved.as_ref().filter(|_| baseline.preparation),
            )?;
            guard()?;
            return Ok(baseline.diff(now, known, current.as_ref(), ctx.historical));
        }
        if op != "terrain.tours.export" {
            return Err(UNAVAILABLE);
        }
        let src = source()?;
        let (cities, sites) = schedule::build_maps(ctx.effective);
        let techs = schedule::build_techs(&src.info);
        let plan = schedule::calculate(
            &tour,
            &src.rows,
            &cities,
            &sites,
            &techs,
            &src.info,
            ("", 0),
        )?;
        let ext = text(a, "format", 10)?;
        let (output, marker) = match ext {
            "ics" => (print::ics(&tour, &plan)?, None),
            "html" => {
                let matching = schedule::reconcile(&tour, &src.rows, &src.info);
                (
                    print::sheet(ctx, &src, &tour, &plan, &matching)?,
                    Some(Snapshot::build(
                        ctx,
                        &tour,
                        Some(&src),
                        &matching,
                        saved.as_ref(),
                    )?),
                )
            }
            _ => return Err(FORMAT),
        };
        if output.len() > LIMIT {
            return Err(team::IO);
        }
        guard()?;
        let Some(path) = dialog(ext, s(&tour, "date"))? else {
            return Ok(json!({"cancelled":true}));
        };
        let name = path.to_str().ok_or(team::IO)?;
        let target = metrics::file_path(name, ext)?;
        guard()?;
        journal::transact(access.root, &mut self.tours.exercise, &guard, |db| {
            if db.version() != version
                || db
                    .saved
                    .iter()
                    .find(|r| r["id"] == tour["id"] && r["sourceKey"] == tour["sourceKey"])
                    != saved.as_ref()
            {
                return Err(journal::CHANGED);
            }
            team::write_checked(target, output.as_bytes(), false, &guard)?;
            let baseline = marker
                .zip(access.root)
                .is_some_and(|(m, root)| m.persist(root, &guard).is_ok());
            Ok((
                json!({"path":name,"format":ext,"visits":plan.visits.len(),"baselineSaved":baseline}),
                false,
            ))
        })
    }
}
