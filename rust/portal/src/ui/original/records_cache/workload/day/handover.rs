//! Infer a waiting party only from a dated follow-up whose source has not
//! changed since the read. An explicit local correction survives until the
//! next observed action, not merely the next refresh.
use super::*;

struct Inference<'a> {
    owner: &'a str,
    at: Option<NaiveDateTime>,
    basis: &'static str,
}

fn local_time(raw: &str) -> Option<NaiveDateTime> {
    timestamp(raw)
        .map(|t| t.naive_local())
        .or_else(|| glpi_pilot::history::parse_date(raw))
}

fn infer<'a>(
    data: &Source<'_>,
    row: &Row,
    personal: &'a Value,
    live: &'a Value,
    offset: FixedOffset,
) -> Inference<'a> {
    let unknown = |basis| Inference {
        owner: "unknown",
        at: None,
        basis,
    };
    let mut read = timestamp(text(personal, "lastReadAt"));
    let mut evidence = &personal["latestAction"];
    if let Some(at) = timestamp(text(live, "read"))
        && read.is_none_or(|old| at >= old)
    {
        read = Some(at);
        evidence = &live["action"];
    }
    let (Some(index), Some(read), Some(at)) = (row.index, read, local_time(text(evidence, "at")))
    else {
        return unknown("Dernière action non établie");
    };
    let cells = &data.table.rows()[index];
    if let Some(col) = data.mapped[3]
        && let Some(changed) = data.mapping.and_then(|m| m.date_at(&cells[col], offset))
        && changed > read.with_timezone(&offset).naive_local()
    {
        return unknown("Fiche modifiée depuis la dernière lecture");
    }
    let fingerprint = text(evidence, "authorFingerprint");
    let matches = |k: usize| {
        !fingerprint.is_empty()
            && data.mapped[k].is_some_and(|c| {
                let name = mapping::norm(&cells[c]);
                !name.is_empty() && crate::hash(name).to_ascii_uppercase() == fingerprint
            })
    };
    let declared = text(evidence, "role");
    let role = if declared.is_empty() {
        match (matches(6), matches(7)) {
            (true, false) => "requester",
            (false, true) => "team",
            _ => "",
        }
    } else {
        declared
    };
    let basis = if !declared.is_empty() {
        "Rôle du dernier suivi"
    } else if !role.is_empty() {
        "Auteur rapproché du relevé"
    } else {
        "Auteur non identifié"
    };
    let action = text(evidence, "action");
    let owner = match role {
        "requester" | "supplier" => "team",
        "team" if matches!(action, "team" | "requester" | "supplier") => action,
        _ => "unknown",
    };
    Inference {
        owner,
        at: Some(at),
        basis,
    }
}

pub(super) fn read(
    ctx: &Context<'_>,
    data: &Source<'_>,
    view: &Projection,
    doc: &Value,
    input: &Input<'_>,
    hours: i64,
) -> Local<Value> {
    let offset = *view.extracted.ok_or(NONE)?.offset();
    let now = input.now;
    let end = now
        .checked_add_signed(chrono::Duration::hours(hours))
        .ok_or(DATE)?;
    let mut items = Vec::new();
    for row in &view.rows {
        let personal = row.saved(doc);
        let live = if ctx.historical || data.cached || data.test || data.demo.is_some() {
            &Value::Null
        } else {
            &input.actions[row.key.as_str()]
        };
        let inferred = infer(data, row, personal, live, offset);
        let due = timestamp(&row.due).filter(|v| *v <= end && stamp(*v, true) == row.due);
        let waiting = crate::signals::status(&row.status) == 4;
        let no_next = !list(personal, "checklist")
            .iter()
            .any(|task| task["done"] != true)
            && timestamp(text(personal, "reminderAt")).is_none_or(|v| v < now)
            && timestamp(text(personal, "snoozedUntil")).is_none_or(|v| v <= now);
        let newer = inferred
            .at
            .zip(local_time(text(personal, "waitingCorrectedAt")))
            .is_some_and(|(at, edited)| at > edited);
        let corrected = if newer {
            ""
        } else {
            text(personal, "waitingFor")
        };
        let owner = if corrected.is_empty() {
            inferred.owner
        } else {
            corrected
        };
        let value = json!({"ticketKey":row.key,"id":row.id,"title":row.title,"due":due.map(|t|stamp(t,false)),
            "waiting":waiting,"noNext":no_next,"inferred":inferred.owner,"at":inferred.at.map(|at|wall_stamp(at,false)),
            "basis":inferred.basis,"waitingFor":corrected});
        items.push((Reverse(owner == "team"), due.is_none(), due, value));
    }
    items.sort_by_key(|r| (r.0, r.1, r.2));
    let items = items.into_iter().map(|(_, _, _, v)| v).collect::<Vec<_>>();
    Ok(
        json!({"items":items,"end":stamp(end,false),"now":stamp(now,false),"extractedAt":ctx.extracted_at}),
    )
}
