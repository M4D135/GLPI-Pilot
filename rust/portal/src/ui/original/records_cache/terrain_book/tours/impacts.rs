//! Evaluate two possible plans against the same saved register. Neither the
//! original document nor the operator's current draft may move in a preview.
use super::*;

fn evaluate(ctx: &Context<'_>, src: &Source, t: &Value) -> Local<Value> {
    let mut copy = t.clone();
    adjust::rebuild(
        ctx,
        src,
        s(t, "sourceKey"),
        &mut copy,
        &json!({}),
        &team::stamp(),
    )?;
    let mut places = Vec::new();
    let mut late = 0;
    let mut unavailable = 0;
    let mut travel = 0;
    let mut km = None;
    let mut road = None;
    for offset in (0..rows(&copy, "stops")?.len()).step_by(200) {
        let data = schedule::answer(
            ctx,
            "terrain.tours.calculate",
            &json!({"offset":offset,"limit":200}),
            0,
            &copy,
            src,
        )?;
        if offset == 0 {
            let tech = rows(&data, "technicians")?;
            let sum = |k: &str| -> Option<f64> {
                if tech.is_empty() {
                    return None;
                }
                tech.iter().map(|t| t[k].as_f64()).sum()
            };
            km = sum("straightLineKm");
            road = sum("roadKm");
        }
        for visit in rows(&data, "items")? {
            places.push(format!("{} · {}", s(visit, "place"), s(visit, "address")));
            travel += visit["travelMinutesUsed"].as_i64().ok_or(document::BAD)?;
            late += usize::from(visit["late"] == true || visit["dueExceeded"] == true);
            unavailable +=
                usize::from(visit["siteClosed"] == true || visit["technicianUnavailable"] == true);
        }
    }
    Ok(
        json!({"visits":places.len(),"places":places,"late":late,"unavailable":unavailable,"travel":travel,"km":km,"road":road}),
    )
}
impl Tours {
    pub(in super::super) fn preview(
        &mut self,
        ctx: &Context<'_>,
        access: Access<'_>,
        old: &Value,
        next: &Value,
        tickets: &[Value],
        guard: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        let key = access.source;
        let changed = tickets.iter().map(|r| s(r, "id")).collect::<BTreeSet<_>>();
        let before = Source::read(ctx, key, old)?;
        let after_ctx = Context {
            effective: ctx.saved,
            ..*ctx
        };
        let after = Source::read(&after_ctx, key, next)?;
        journal::transact(access.root, &mut self.exercise, &guard, |db| {
            let mut output = Vec::new();
            for t in db.saved.iter().filter(|t| t["sourceKey"] == key) {
                if !rows(t, "tickets")?
                    .iter()
                    .any(|r| changed.contains(s(r, "ticketId")))
                {
                    continue;
                }
                guard()?;
                let pair = |res: Local<Value>| match res {
                    Ok(v) => (v, ""),
                    Err(e) => (Value::Null, e),
                };
                let (left, a) = pair(evaluate(ctx, &before, t));
                let (right, b) = pair(evaluate(&after_ctx, &after, t));
                output.push(json!({"name":t["name"],"date":t["date"],"before":left,"after":right,"beforeReason":a,"afterReason":b}));
            }
            Ok((Value::Array(output), false))
        })
    }
}
