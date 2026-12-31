use super::*;
use glpi_pilot::{day::DayFacts, ticket::treatment::contains};

fn personal(row: &Row, p: &Value) -> DayFacts {
    let instant = |k: &str| timestamp(text(p, k)).map(ticks);
    DayFacts {
        mine: row.mine,
        active: row.active,
        saved: row.stored.is_some(),
        pinned: p["pinned"] == true,
        queued: p["queueOrder"].is_number(),
        reminder: instant("reminderAt"),
        acknowledged: instant("reminderAcknowledgedAt"),
        snoozed_until: instant("snoozedUntil"),
    }
}

pub(super) fn view(
    ctx: &Context<'_>,
    a: &Value,
    doc: &mut Value,
    input: &Input<'_>,
    view: &Projection,
) -> Local<Value> {
    let scope = a
        .get("scope")
        .map_or_else(
            || Some(doc["dayScope"].as_u64().unwrap_or_default()),
            Value::as_u64,
        )
        .filter(|&n| n <= 6)
        .ok_or("Valeur numérique hors limites : scope")? as u8;
    let search = if a["search"].is_null() {
        text(doc, "daySearch")
    } else {
        field(a, "search", 300, "Champ texte invalide : search")?
    }
    .to_owned();
    let (page, size) = page(a)?;
    let day = export::day(a, ctx.today)?.to_string();
    let now = ticks(input.now);
    let mut selected = Vec::new();
    for row in &view.rows {
        let p = row.saved(doc);
        let facts = personal(row, p);
        let Some(decision) = facts.decide(scope, now).filter(|d| d.visible) else {
            continue;
        };
        if !search.is_empty()
            && !contains(
                &format!("{} {} {} {}", row.id, row.title, row.city, text(p, "notes")),
                &search,
            )
        {
            continue;
        }
        let order = p["queueOrder"].as_u64().unwrap_or(u64::MAX);
        selected.push((order, Reverse(decision.due), Reverse(facts.pinned), row));
    }
    selected.sort_by(|x, y| {
        x.0.cmp(&y.0)
            .then_with(|| x.1.cmp(&y.1))
            .then_with(|| x.2.cmp(&y.2))
            .then_with(|| demo::vues::by_text(&x.3.id, &y.3.id))
    });
    let rows=selected.iter().skip(page*size).take(size).map(|(_,Reverse(due),Reverse(pinned),row)|{
        let p=row.saved(doc);
        json!({"ticketKey":row.key,"rowIndex":row.index,"id":row.id,"title":row.title,"status":row.status,
            "city":row.city,"due":row.due,"active":row.active,"inSource":row.index.is_some(),"mine":row.mine,
            "priority":row.priority,"queueOrder":p["queueOrder"],"pinned":pinned,"reminderAt":p["reminderAt"],
            "snoozedUntil":p["snoozedUntil"],"reminderDue":due,"saved":row.stored.is_some()})
    }).collect::<Vec<_>>();
    let mut tours = input
        .tours
        .iter()
        .filter(|t| {
            let owner = text(t, "technicianKey");
            text(t, "date") == day
                && (view.identity.is_empty() || owner.is_empty() || owner == view.identity)
        })
        .collect::<Vec<_>>();
    tours.sort_by(|a, b| {
        text(a, "startTime")
            .cmp(text(b, "startTime"))
            .then_with(|| demo::vues::by_text(text(a, "name"), text(b, "name")))
    });
    let tours = tours
        .into_iter()
        .map(|t| {
            json!({"tourId":t["tourId"],"name":t["name"],"date":t["date"],
        "state":t["state"],"startTime":t["startTime"],"endTime":t["endTime"],
        "technicianKey":t["technicianKey"],"ticketIds":t["ticketIds"]})
        })
        .collect::<Vec<_>>();
    let briefing = briefing::read(ctx, view, doc, input)?;
    Ok(
        json!({"revision":ctx.revision,"scope":scope,"search":search,"page":page,"pageSize":size,"total":selected.len(),
        "sourceDate":view.extracted.map(|_|ctx.extracted_at),"complete":view.complete,
        "personalTechnician":view.identity,"personalName":view.name,"rows":rows,"briefing":briefing,
        "tours":tours,"templates":doc["checklistTemplates"],"desktopReminders":doc["desktopReminders"].as_bool().unwrap_or(true)}),
    )
}
