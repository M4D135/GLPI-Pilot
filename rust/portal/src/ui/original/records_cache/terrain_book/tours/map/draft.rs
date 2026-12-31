//! Preview runs the same grouping as the planner, but cannot modify the
//! journal. Apply checks the selection, the session and the persisted draft.
use super::*;
const INVALIDATED: &str =
    "La sélection ou le planning a changé. Préparez à nouveau l’aperçu de tournée.";
const REPLACE: &str = "Enregistrez la tournée en cours ou confirmez l’abandon de son brouillon avant de changer de tournée.";
pub(super) struct Preview {
    token: String,
    draft_version: u64,
    persisted: Option<String>,
    tour: Value,
}
impl View {
    pub(super) fn preview(
        &mut self,
        ctx: &Context<'_>,
        access: Access<'_>,
        a: &Value,
        source: &Source,
        session: &Session,
    ) -> Local<Value> {
        let worker = text(a, "technicianKey", 400)?;
        let name = if worker.is_empty() {
            "À attribuer"
        } else {
            rows(&source.info, "technicians")?
                .iter()
                .find(|t| t["key"] == worker)
                .map(|t| s(t, "name"))
                .ok_or("Le technicien de la tournée n’est pas présent dans ce relevé.")?
        };
        let request =
            json!({"name":text(a,"name",120)?,"date":text(a,"date",10)?,"technician":worker});
        let selected = self.selected.iter().copied().collect::<Vec<_>>();
        let tour = document::create(
            ctx,
            source,
            access.source,
            &selected,
            &request,
            &team::stamp(),
        )?;
        let (cities, sites) = schedule::build_maps(ctx.effective);
        let mut located = 0usize;
        let mut stops = Vec::new();
        for stop in rows(&tour, "stops")? {
            let place = schedule::place_name(s(stop, "cityId"), s(stop, "siteId"), &cities, &sites);
            let point = adjust::point(ctx, &schedule::place_key_of_stop(stop))?;
            let count = rows(stop, "ticketIds")?.len();
            located += count;
            stops.push(json!({"place":place,"count":count,"date":tour["date"],"point":point}));
        }
        let count = rows(&tour, "tickets")?.len();
        let token = team::guid()?;
        let current = session
            .draft
            .as_ref()
            .filter(|_| session.dirty)
            .map_or("", |t| s(t, "name"));
        let result = json!({"token":token,"revision":ctx.revision,"name":tour["name"],"date":tour["date"],"technician":name,
                "tickets":count,"unlocated":count.checked_sub(located).ok_or(UNAVAILABLE)?,"stops":stops,
                "dirtyDraft":session.dirty,"currentDraftName":current,"simulation":false});
        self.preview = Some(Preview {
            token,
            draft_version: session.version,
            persisted: session.kept.clone(),
            tour,
        });
        Ok(result)
    }
    pub(super) fn apply(
        &mut self,
        a: &Value,
        session: &mut Session,
        access: Access<'_>,
        exercise: &mut journal::Register,
        guard: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        let token = text(a, "previewToken", 40)?;
        let offer = self
            .preview
            .as_ref()
            .filter(|p| p.token == token && p.draft_version == session.version)
            .ok_or(INVALIDATED)?;
        if session.dirty && !flag(a, "discardDraft", false)? {
            return Err(REPLACE);
        }
        let mut next = session.clone();
        let result = journal::transact(access.root, exercise, guard, |db| {
            if db.version() != offer.persisted {
                return Err(INVALIDATED);
            }
            next.base = None;
            next.replace(Some(offer.tour.clone()), true)?;
            db.keep(&mut next, &team::stamp())?;
            Ok((
                json!({"tourId":offer.tour["id"],"draftVersion":next.version,"revision":self.revision,"saved":false,"simulation":false}),
                true,
            ))
        })?;
        *session = next;
        self.preview = None;
        Ok(result)
    }
}
