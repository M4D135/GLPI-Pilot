//! Projection used on re-entering the Collection page. A stored capture is
//! not evidence that the documents in the library are still usable today.
use super::*;
impl Journal<'_> {
    pub(crate) fn ready_now(&self, id: &str) -> Result<Value> {
        let r = self.find(id)?;
        let (mut incomplete, mut missing, mut unconfirmed, mut conflicts, mut eligible) =
            (0usize, 0usize, 0usize, 0usize, 0usize);
        self.for_each(&r, |e| {
            let d = self.ticket(&e.target)?;
            let has = d.as_ref().is_some_and(|d| d.read_at.is_some());
            let complete = d.as_ref().is_some_and(Doc::complete);
            let fresh = d.as_ref().is_some_and(Doc::confirmed);
            let conflict = d.as_ref().is_some_and(|d| d.conflict_count() > 0);
            incomplete += usize::from(!complete);
            missing += usize::from(!has);
            unconfirmed += usize::from(!fresh);
            conflicts += usize::from(conflict);
            eligible += usize::from(has && complete && fresh && !conflict);
            Ok(())
        })?;
        let n = r.targeted;
        let ready = n != 0 && eligible == n;
        let mut message = format!(
            "{eligible} / {n} fiches complètes, confirmées et sans conflit dans la bibliothèque actuelle."
        );
        if !ready {
            message.push_str(" Les autres contenus restent conservés ; leurs motifs doivent être examinés avant un import de connaissances.")
        }
        Ok(
            json!({"available":true,"tickets":n,"eligibleTickets":eligible,"withIndexedSolution":null,"indexedSolutions":null,
            "incomplete":incomplete,"missingContent":missing,"unconfirmed":unconfirmed,"conflicts":conflicts,"isReady":ready,"message":message}),
        )
    }
    pub(crate) fn completion(&self, owner: &Lease, report: &mut Value) -> Result<bool> {
        if self.role != owner.role || self.db.state.site != owner.site {
            return Err(DENIED);
        }
        let id = owner.id();
        let readiness = self.ready_now(id)?;
        let ready = report["isSuccessful"] == true && readiness["isReady"] == true;
        if ready {
            self.edit(|t, runs| {
                let r = runs
                    .iter()
                    .find(|r| r.id == id && r.status == "completed" && r.verified)
                    .ok_or(EXPIRED)?;
                put(
                    t,
                    &format!("capture-v1/success/{}", r.context.fingerprint),
                    &r.ended.as_ref().ok_or(IO)?,
                )
            })?;
        }
        report["readiness"] = readiness;
        report["collectionState"] = json!(if ready { "completed" } else { "attention" });
        Ok(ready)
    }
    // Read-only summary of the newest finished run, without a live context
    // and without writing (unlike latest(), which recovers running runs).
    // Fills report, readiness, availability and the state run identity of a
    // `library.collection.get` model; availability stays false.
    pub(crate) fn saved_summary(&self, model: &mut Value) -> Result<()> {
        let Some(r) = self.catalog()?.into_iter().find(|r| r.status != "running") else {
            return Ok(());
        };
        let report = self.report(&r.id)?;
        let mut quality = self.ready_now(&r.id)?;
        let receipt = self.reception(&r, 0)?;
        for k in ["withIndexedSolution", "indexedSolutions"] {
            quality[k] = receipt[k].clone();
        }
        let n = r.targeted;
        let missing = quality["missingContent"].as_u64().ok_or(IO)? as usize;
        let complete = n.saturating_sub(quality["incomplete"].as_u64().ok_or(IO)? as usize);
        let fresh = n.saturating_sub(quality["unconfirmed"].as_u64().ok_or(IO)? as usize);
        let saved = n.saturating_sub(missing);
        model["availability"] = json!({"runId":r.id,"checkedAt":time(),"observed":n,"stored":saved,"complete":complete,
            "partial":saved.saturating_sub(complete),"missing":missing,"confirmed":fresh,"unconfirmed":saved.saturating_sub(fresh),"invalid":0,"archived":0});
        model["state"]["runId"] = json!(r.id);
        model["state"]["state"] = json!(match r.status.as_str() {
            "completed" if report["isSuccessful"] == true && quality["isReady"] == true =>
                "completed",
            "completed" | "failed" => "attention",
            "cancelled" => "interrupted",
            s => s,
        });
        model["state"]["held"] = json!(matches!(
            model["state"]["state"].as_str(),
            Some("interrupted" | "attention" | "paused" | "stopped")
        ));
        model["report"] = report;
        model["readiness"] = quality;
        self.guard()
    }
    pub(crate) fn overview(
        &self,
        ctx: &Context,
        activity: Value,
        scope: Value,
        model: &mut Value,
    ) -> Result<()> {
        self.recover()?;
        for key in [
            "teams",
            "available",
            "catalog",
            "coverage",
            "preflight",
            "warnings",
            "message",
            "inventory",
        ] {
            model[key] = scope[key].clone();
        }
        model["activity"] = activity;
        let Some(r) = self.matching(ctx, "")? else {
            return Ok(());
        };
        let report = self.report(&r.id)?;
        let mut quality = self.ready_now(&r.id)?;
        let receipt = self.reception(&r, 0)?;
        for k in ["withIndexedSolution", "indexedSolutions"] {
            quality[k] = receipt[k].clone();
        }
        let n = r.targeted;
        let missing = quality["missingContent"].as_u64().ok_or(IO)? as usize;
        let complete = n.saturating_sub(quality["incomplete"].as_u64().ok_or(IO)? as usize);
        let fresh = n.saturating_sub(quality["unconfirmed"].as_u64().ok_or(IO)? as usize);
        let saved = n.saturating_sub(missing);
        model["availability"] = json!({"runId":r.id,"checkedAt":time(),"observed":n,"stored":saved,"complete":complete,
            "partial":saved.saturating_sub(complete),"missing":missing,"confirmed":fresh,"unconfirmed":saved.saturating_sub(fresh),"invalid":0,"archived":0});
        model["state"]["runId"] = json!(r.id);
        model["state"]["state"] = json!(match r.status.as_str() {
            "completed" if report["isSuccessful"] == true && quality["isReady"] == true =>
                "completed",
            "completed" | "failed" => "attention",
            "cancelled" => "interrupted",
            s => s,
        });
        model["state"]["held"] = json!(matches!(
            model["state"]["state"].as_str(),
            Some("interrupted" | "attention" | "paused" | "stopped")
        ));
        model["state"]["lastSuccess"] = json!(get::<String>(
            &self.db.db,
            &format!("capture-v1/success/{}", ctx.fingerprint)
        )?);
        if let Some(plan) = get::<Plan>(&self.db.db, &format!("capture-v1/{}/plan", r.id))? {
            plan.validate(ctx)?;
            if !plan.scope.is_null() {
                model["scope"] = plan.scope.clone();
                model["state"]["scope"] = plan.scope;
                model["state"]["scopeRunId"] = json!(r.id);
                model["inventory"] = plan.inventory;
            }
        }
        model["report"] = report;
        model["readiness"] = quality;
        self.guard()
    }
}
