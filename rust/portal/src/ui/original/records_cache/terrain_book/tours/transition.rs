//! Review the shared agenda outside the tour register lock. A permit is
//! created in the host, never from a web message. Recalculate its signature
//! under the write lock: a draft, assignment or location may have changed.
use super::*;
const CHECK: &str = "Le planning a changé depuis le contrôle du calendrier. Rechargez la tournée.";
const REQUIRED: &str = "La tournée prête demande des tickets rapprochés et localisés, des techniciens affectés et un planning respectant les ouvertures et fenêtres horaires.";
pub(super) struct Review(String);
pub(in crate::ui::original::records_cache::terrain_book) struct Permit(String);
impl Review {
    pub(super) fn proposed(
        ctx: &Context<'_>,
        src: &Source,
        tour: &Value,
        db: &journal::Register,
        prefs: Option<&crate::harvest::dispatch::Book>,
    ) -> Local<Self> {
        let content = serde_json::to_vec(&(
            ctx.revision,
            ctx.effective,
            &src.rows,
            &src.info,
            src.stamp.as_str(),
            tour,
            db,
            prefs,
        ))
        .map_err(|_| CHECK)?;
        Ok(Self(crate::hash(content)))
    }
    pub(super) fn check(&self, permit: Permit) -> Local<()> {
        if self.0 != permit.0 {
            return Err(CHECK);
        }
        Ok(())
    }
}
fn check(issues: &[Value], a: &Value) -> Local<()> {
    if issues.iter().any(|v| v["kind"] == "tour-time-invalid") {
        return Err(
            "Corrigez les horaires ambigus ou inexistants de la tournée avant de la déclarer prête.",
        );
    }
    if issues
        .iter()
        .any(|v| matches!(s(v, "severity"), "warning" | "danger"))
        && (!flag(a, "allowCalendarConflicts", false)?
            || text(a, "calendarConflictFingerprint", 64)?
                != demo::diary::live::schedule::changes::review::fingerprint(issues)?)
    {
        return Err(
            "Le calendrier commun signale un conflit à arbitrer. Recalculez la tournée et confirmez les conflits signalés.",
        );
    }
    Ok(())
}
impl Reply {
    pub(in crate::ui::original::records_cache::terrain_book) fn permit(
        &mut self,
        a: &Value,
        review: impl FnOnce(&Scheduled) -> Local<Vec<Value>>,
    ) -> Local<Option<Permit>> {
        let Some(seal) = self.pending.take() else {
            return Ok(None);
        };
        let issues = review(self.proposal.as_ref().ok_or(CHECK)?)?;
        check(&issues, a)?;
        Ok(Some(Permit(seal.0)))
    }
}

pub(super) fn transition(
    ctx: &Context<'_>,
    src: &Source,
    tour: &mut Value,
    a: &Value,
    now: &str,
) -> Local<()> {
    let old = s(tour, "state");
    let target = text(a, "state", 20)?;
    let reason = text(a, "reason", 1000)?;
    if !matches!(target, "draft" | "ready" | "done") || old == target {
        return Err("Choisissez un autre état de préparation.");
    }
    if old == "done" && target != "draft" || target == "done" && old != "ready" {
        return Err(
            "Une tournée doit être prête avant d’être effectuée ; revenez au brouillon pour la modifier.",
        );
    }
    if reason.trim().is_empty()
        || reason
            .chars()
            .any(|ch| ch.is_control() && !matches!(ch, '\r' | '\n' | '\t'))
    {
        return Err("Indiquez le motif du changement d’état.");
    }
    let stops = rows(tour, "stops")?;
    if target == "ready" {
        let (cities, sites) = schedule::build_maps(ctx.effective);
        let techs = schedule::build_techs(&src.info);
        let plan =
            schedule::calculate(tour, &src.rows, &cities, &sites, &techs, &src.info, ("", 0))?;
        let assigned = stops
            .iter()
            .map(|stop| rows(stop, "ticketIds").map(<[Value]>::len))
            .sum::<Local<usize>>()?;
        if !plan.can_export
            || assigned != rows(tour, "tickets")?.len()
            || stops
                .iter()
                .any(|v| s(v, "technicianKey").is_empty() && s(tour, "technicianKey").is_empty())
            || plan
                .visits
                .iter()
                .any(|v| v.late || v.site_closed || v.tech_unavailable)
            || plan.technicians.iter().any(|v| v["outsideDay"] == true)
        {
            return Err(REQUIRED);
        }
    }
    if target == "done" {
        let instant = chrono::DateTime::parse_from_rfc3339(now).map_err(|_| INVALID)?;
        let today = crate::schedule::local_time(instant.timestamp())
            .ok_or(INVALID)?
            .date()
            .to_string();
        for stop in stops {
            let day = match s(stop, "date") {
                "" => s(tour, "date"),
                day => day,
            };
            if day > today.as_str() {
                return Err("Une visite future ne peut pas être déclarée effectuée.");
            }
        }
    }
    let change = json!({"from":old,"to":target,"at":now,"reason":reason.trim()});
    let history = tour["stateHistory"].as_array_mut().ok_or(document::BAD)?;
    history.push(change);
    if history.len() > 100 {
        history.remove(0);
    }
    tour["state"] = json!(target);
    document::validate_tour(tour)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn permission_requires_exact_calendar_evidence_and_unambiguous_time() {
        let issues = [
            json!({"kind":"busy","severity":"warning","message":"Conflit synthétique","occurrenceKeys":["visit:1"]}),
        ];
        let stamp = demo::diary::live::schedule::changes::review::fingerprint(&issues).unwrap();
        let mut a = json!({"calendarConflictFingerprint":stamp,"allowCalendarConflicts":true});
        assert!(check(&issues, &a).is_ok());
        a["allowCalendarConflicts"] = json!(false);
        assert!(check(&issues, &a).is_err());
        a["allowCalendarConflicts"] = json!(true);
        a["calendarConflictFingerprint"] = json!("ancien");
        assert!(check(&issues, &a).is_err());
        assert!(check(&[json!({"kind":"tour-time-invalid"})], &a).is_err());
        assert!(
            Review("moved".into())
                .check(Permit("before".into()))
                .is_err()
        );
    }
}
