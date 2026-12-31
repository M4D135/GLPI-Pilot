//! Brief against the previous session only. A scope mismatch, a stale
//! capture, or an import without verified provenance cannot imply a change.
use super::*;
use glpi_pilot::day::BriefFacts;

fn local(v: Instant) -> NaiveDateTime {
    crate::schedule::local_time(v.timestamp())
        .and_then(|d| d.with_nanosecond(v.timestamp_subsec_nanos()))
        .unwrap_or_else(|| v.naive_local())
}
fn shown(v: Instant) -> String {
    local(v).format("%d/%m/%Y %H:%M").to_string()
}
fn deadline(value: &str) -> &str {
    if value.is_empty() {
        "non renseignée"
    } else {
        value
    }
}
fn wall_ticks(v: NaiveDateTime) -> i64 {
    ticks(v.and_utc().fixed_offset())
}

fn compare(lines: &mut Vec<Value>, row: &Row, old: Option<&Value>, comparable: bool, now: i64) {
    let due = timestamp(&row.due)
        .map(local)
        .or_else(|| glpi_pilot::history::parse_date(&row.due));
    let signals = BriefFacts {
        mine: row.mine,
        priority: row.priority,
        status: i32::from(crate::signals::status(&row.status)),
        due: due.map(wall_ticks),
        previously_mine: old.map(|v| v["mine"] == true),
        status_changed: old.is_some_and(|v| text(v, "status") != row.status),
        due_changed: old.is_some_and(|v| text(v, "due") != row.due),
    }
    .changes(comparable, now);
    let mut add = |kind: &str, message: String| {
        if lines.len() < 1000 {
            lines
                .push(json!({"ticketKey":row.key,"ticketId":row.id,"kind":kind,"message":message}));
        }
    };
    if signals.priority {
        add("Priorité", format!("Priorité élevée lue · {}", row.title))
    }
    if signals.overdue
        && let Some(date) = due
    {
        let status = if row.status.is_empty() {
            "inconnu"
        } else {
            &row.status
        };
        add(
            "Échéance",
            format!(
                "Échéance affichée dépassée : {} · état lu : {status}",
                date.format("%d/%m/%Y %H:%M")
            ),
        )
    }
    if signals.appeared {
        add(
            "Apparition",
            format!(
                "Nouvellement visible dans mon périmètre · {}. La date réelle d’attribution n’est pas connue.",
                row.title
            ),
        )
    }
    if signals.assigned {
        add("Affectation","Présent désormais dans mon périmètre ; absent de mon périmètre lors du repère précédent.".to_owned())
    }
    if let Some(before) = old {
        if signals.status {
            add(
                "État modifié",
                format!("{} → {}", text(before, "status"), row.status),
            )
        }
        if signals.due {
            add(
                "Échéance modifiée",
                format!("{} → {}", deadline(text(before, "due")), deadline(&row.due)),
            )
        }
    }
}

pub(super) fn read(
    ctx: &Context<'_>,
    view: &Projection,
    doc: &mut Value,
    input: &Input<'_>,
) -> Local<Value> {
    let previous = input.previous;
    let current = view
        .rows
        .iter()
        .filter(|r| r.index.is_some())
        .take(5000)
        .collect::<Vec<_>>();
    let scope = if ctx
        .data
        .is_some_and(|d| !d.cached && !d.test && d.demo.is_none())
    {
        input.scope
    } else {
        ""
    };
    let pair = timestamp(text(previous, "dayBaselineAt"))
        .zip(view.extracted)
        .filter(|(before, at)| {
            !scope.is_empty() && scope == text(previous, "dayBaselineScope") && at >= before
        });
    let mut old = BTreeMap::new();
    if pair.is_some() {
        for p in list(previous, "dayBaseline") {
            old.entry(text(p, "key")).or_insert(p);
        }
    }

    let mut lines = Vec::new();
    let now = wall_ticks(input.now.naive_local());
    for row in &current {
        if lines.len() >= 1000 {
            break;
        }
        compare(
            &mut lines,
            row,
            old.get(row.key.as_str()).copied(),
            pair.is_some(),
            now,
        );
    }
    let mut summary = "Briefing de cette session".to_owned();
    if let Some(at) = timestamp(text(previous, "lastSessionStartedAt")) {
        summary.push_str(&format!(" · session précédente ouverte le {}", shown(at)))
    } else {
        summary.push_str(" · premier repère")
    }
    if let Some((before, at)) = pair {
        summary.push_str(&format!(
            ". Comparaison du repère observé le {} avec le relevé du {}.",
            shown(before),
            shown(at)
        ));
    } else {
        summary.push_str(
            ". Aucun repère comparable dans ce périmètre ; les changements ne sont pas déduits.",
        );
    }
    if !view.complete {
        summary.push_str(" Couverture partielle ou non confirmée.")
    }
    summary.push_str(" Les absences ne prouvent aucune clôture. Les échéances utilisent les valeurs collectées ; relire les tickets anciens avant intervention.");
    if current.len() >= 5000 {
        summary.push_str(" Repère limité aux 5 000 premiers dossiers.")
    }

    if !ctx.historical
        && !scope.is_empty()
        && view.extracted.is_some()
        && (text(doc, "dayBaselineScope") != scope
            || timestamp(text(doc, "dayBaselineAt")) != view.extracted)
    {
        if scope.encode_utf16().count() > 64
            || current.iter().any(|r| {
                r.status.encode_utf16().count() > 500 || r.due.encode_utf16().count() > 100
            })
        {
            return Err("Le repère de briefing est invalide ou dépasse 5 000 dossiers.");
        }
        let observations = current
            .into_iter()
            .map(|r| {
                json!({"key":r.key,"id":r.id,"title":r.title,
            "status":r.status,"due":r.due,"mine":r.mine,"priority":r.priority})
            })
            .collect();
        doc["dayBaseline"] = Value::Array(observations);
        doc["dayBaselineScope"] = json!(scope);
        doc["dayBaselineAt"] = json!(ctx.extracted_at);
    }
    Ok(json!({"summary":summary,"lines":lines}))
}
