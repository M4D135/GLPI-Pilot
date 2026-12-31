use super::*;
use glpi_pilot::observations::Task;

fn ticks(at: NaiveDateTime) -> i64 {
    let t = at.and_utc();
    (t.timestamp() + 62_135_596_800) * 10_000_000 + i64::from(t.timestamp_subsec_nanos() / 100)
}
fn when(date: NaiveDateTime) -> String {
    date.format("%d/%m/%Y %H:%M").to_string()
}

fn hours(start: NaiveDateTime, end: NaiveDateTime) -> String {
    let hours = (ticks(end) - ticks(start)) as f64 / 36_000_000_000.;
    let formatted = format!("{hours:.1}");
    let (whole, tenths) = formatted.split_once('.').unwrap_or((&formatted, "0"));
    let mut result = String::new();
    for (i, c) in whole.chars().enumerate() {
        if i > 0 && (whole.len() - i).is_multiple_of(3) {
            result.push('\u{202f}')
        }
        result.push(c);
    }
    format!("{result},{tenths} h")
}

fn wait(item: &Value, read: NaiveDateTime) -> [String; 2] {
    let start = date(text(item, "waitingStart"));
    let end = date(text(item, "waitingEnd"));
    let ongoing = matches!(
        norm(text(item, "status")).as_str(),
        "en attente" | "waiting" | "pending"
    );
    let duration = start
        .zip(end.or(ongoing.then_some(read)))
        .filter(|(a, b)| b >= a)
        .map_or_else(|| "durée indéterminée".to_owned(), |(a, b)| hours(a, b));
    let end = end.map(when).unwrap_or_else(|| {
        if ongoing {
            "date de lecture".into()
        } else {
            "fin inconnue".into()
        }
    });
    [
        "Mise en attente observée".to_owned(),
        format!(
            "{} · {} → {end} · {duration}",
            text(item, "waitingReason"),
            start.map(when).unwrap_or_default()
        ),
    ]
}

fn response(item: &Value) -> (&'static str, &'static str) {
    match norm(text(item, "authorRole")).as_str() {
        "requester" | "demandeur" => (
            "Demandeur",
            "Réponse d’un intervenant non observée après cet échange",
        ),
        "technician" | "technicien" => (
            "Technicien",
            "Réponse du demandeur non observée après cet échange",
        ),
        _ => (
            "Non déterminée",
            "Origine de l’auteur non renseignée ; attente de réponse indéterminée",
        ),
    }
}
fn exchange(time: NaiveDateTime, item: &Value) -> [String; 2] {
    let (role, answer) = response(item);
    [
        "Dernier échange daté et origine".to_owned(),
        format!(
            "{} · {} · {role}\n{answer}",
            when(time),
            text(item, "author")
        ),
    ]
}

// The deadline engine treats an explicitly invalid due date differently
// from an absent due date. Only the latter may use the planned end.
fn task(item: &Value, observed: NaiveDateTime) -> Local<glpi_pilot::observations::Deadline> {
    let due = text(item, "due");
    let input = json!({"observed":ticks(observed),"explicit":!due.is_empty(),"due":date(due).map(ticks),
        "plannedEnd":date(text(item,"plannedEnd")).map(ticks),"finished":date(text(item,"completedAt")).is_some(),
        "status":norm(text(item,"status"))});
    Ok(serde_json::from_value::<Task>(input)
        .map_err(|_| BAD)?
        .assess())
}

pub(super) fn summary(detail: &Value, read: NaiveDateTime) -> Local<Vec<[String; 2]>> {
    let items = observations(detail)?;
    let (mut tasks, mut overdue, mut undated) = (0usize, 0usize, 0usize);
    let (mut pending, mut unknown) = (0usize, 0usize);
    let mut waits = Vec::new();
    let mut next = None::<(NaiveDateTime, &Value)>;
    let mut last = None::<(NaiveDateTime, &Value)>;
    for item in &items {
        let waiting =
            !text(item, "waitingStart").is_empty() || !text(item, "waitingReason").is_empty();
        let kind = text(item, "kind");
        if kind == "task" || waiting {
            let observed = instant(&item["observedAt"])
                .map(local)
                .transpose()?
                .unwrap_or(read);
            if waiting {
                waits.push(wait(item, observed));
            }
            if kind == "task" {
                let result = task(item, observed)?;
                tasks += 1;
                overdue += usize::from(result.overdue == Some(true));
                undated += usize::from(result.overdue.is_none());
                if result.completed != Some(true)
                    && let Some(start) = date(text(item, "plannedStart"))
                    && start >= read
                    && next.is_none_or(|(time, _)| start < time)
                {
                    next = Some((start, item));
                }
            }
        }
        if kind == "validation" {
            match norm(text(item, "status")).as_str() {
                "en attente" | "waiting" | "pending" | "demande" | "demandee" | "2" => pending += 1,
                "acceptee" | "accepted" | "refusee" | "refused" | "3" | "4" => {}
                _ => unknown += 1,
            }
        }
        if kind == "followup"
            && let Some(at) = date(text(item, "date"))
            && last.is_none_or(|(time, _)| at > time)
        {
            last = Some((at, item));
        }
    }
    let next = next.map_or_else(
        || "Aucune prochaine date explicite collectée".to_owned(),
        |(start, item)| {
            format!(
                "{} · {} · {}",
                when(start),
                text(item, "title"),
                text(item, "owner")
            )
        },
    );
    let mut rows = vec![
        [
            "Tâches avec échéance dépassée".to_owned(),
            format!("{overdue} confirmées sur {tasks} lues ; {undated} indéterminées"),
        ],
        ["Prochaine tâche planifiée lue".to_owned(), next],
        [
            "Validations en attente".to_owned(),
            format!("{pending} confirmées ; {unknown} états indéterminés"),
        ],
    ];
    if let Some((at, item)) = last {
        rows.push(exchange(at, item))
    }
    rows.extend(waits);
    Ok(rows)
}

fn timestamp_value(dt: NaiveDateTime) -> String {
    let mut time = dt.format("%Y-%m-%dT%H:%M:%S").to_string();
    let fraction = dt.nanosecond() / 100;
    if fraction != 0 {
        time.push_str(format!(".{fraction:07}").trim_end_matches('0'))
    }
    time
}

/// Detailed rows use the same validated observations and deadline engine as
/// the compact treatment summary. Missing or ambiguous data remains null.
pub(in crate::ui::original::records_cache::personal) fn report(
    detail: &Value,
    now: DateTime<FixedOffset>,
) -> Local<Value> {
    let read = instant(&detail["readAt"]).ok_or(BAD)?;
    let mut tasks = Vec::new();
    let mut validations = Vec::new();
    let mut waits = Vec::new();
    let mut last = None::<(NaiveDateTime, Value)>;
    let mut pending_count = 0usize;
    let mut late_count = 0usize;
    for item in observations(detail)? {
        let s = |name| text(&item, name);
        let observed_at = if item["observedAt"].is_null() {
            &detail["readAt"]
        } else {
            &item["observedAt"]
        };
        let at = local(instant(observed_at).ok_or(BAD)?)?;
        let section = s("sourceSection");
        match s("kind") {
            "task" => {
                let d = task(&item, at)?;
                let end = date(s("plannedEnd"));
                let (due, basis) = if !s("due").is_empty() {
                    (date(s("due")), "échéance affichée")
                } else if end.is_some() {
                    (end, "fin planifiée")
                } else {
                    (None, "échéance inconnue")
                };
                late_count += usize::from(d.overdue == Some(true));
                tasks.push(json!({"title":s("title"),"owner":s("owner"),"due":due.map(timestamp_value),"start":date(s("plannedStart")).map(timestamp_value),"end":end.map(timestamp_value),
                 "completed":d.completed,"overdue":d.overdue,"observedAt":observed_at,
                 "evidence":format!("{section} · {basis} · comparaison à la date de lecture")}));
            }
            "validation" => {
                let requested = date(s("requestedAt"));
                let pending = match norm(s("status")).as_str() {
                    "en attente" | "waiting" | "pending" | "demande" | "demandee" | "2" => {
                        Some(true)
                    }
                    "acceptee" | "accepted" | "refusee" | "refused" | "3" | "4" => Some(false),
                    _ => None,
                };
                pending_count += usize::from(pending == Some(true));
                let age = requested
                    .filter(|v| pending == Some(true) && *v <= at)
                    .map(|v| (ticks(at) - ticks(v)) as f64 / 864_000_000_000.0);
                validations.push(json!({"title":s("title"),"responsible":s("owner"),"status":s("status"),"requestedAt":requested.map(timestamp_value),
                  "ageDays":age,"pending":pending,"observedAt":observed_at,"evidence":format!("{section} · ancienneté calculée à la date de lecture")}));
            }
            "followup" => {
                if let Some(date) = date(s("date"))
                    && last.as_ref().is_none_or(|(t, _)| date > *t)
                {
                    let (role, answer) = response(&item);
                    last = Some((
                        date,
                        json!({"author":s("author"),"role":role,"date":timestamp_value(date),"content":s("title"),"waitingFor":answer}),
                    ));
                }
            }
            _ => (),
        }
        if !s("waitingStart").is_empty() || !s("waitingReason").is_empty() {
            let start = date(s("waitingStart"));
            let end = date(s("waitingEnd"));
            let ongoing = matches!(
                norm(s("status")).as_str(),
                "en attente" | "waiting" | "pending"
            );
            let hours = start
                .zip(end.or(ongoing.then_some(at)))
                .filter(|(a, b)| b >= a)
                .map(|(a, b)| {
                    let span = ticks(b) - ticks(a);
                    const HOUR: i64 = 36_000_000_000;
                    if span % HOUR == 0 {
                        json!(span / HOUR)
                    } else {
                        json!(span as f64 / HOUR as f64)
                    }
                });
            waits.push(json!({"reason":s("waitingReason"),"start":start.map(timestamp_value),"end":end.map(timestamp_value),"hours":hours,"ongoing":ongoing,
              "evidence":"Période explicitement affichée · aucune durée déduite de la date de création du ticket","observedAt":observed_at}));
        }
    }
    let mut coverage = format!(
        "{} rubriques lues · {} onglets non lus. Les compteurs portent sur les éléments visibles, à leur propre date de lecture. Sans décalage fourni par GLPI, les heures sont interprétées dans le fuseau du poste.",
        list(detail, "sections").len(),
        list(detail, "tabs")
            .iter()
            .filter(|t| t["loaded"] != true)
            .count()
    );
    if now - read > chrono::Duration::hours(1) {
        coverage.push_str(" Actualiser avant toute décision sur les échéances.")
    }
    Ok(
        json!({"tasks":tasks,"validations":validations,"waits":waits,"lastExchange":last.map(|(_,v)|v),
      "readAt":detail["readAt"],"coverage":coverage,"overdueTasks":late_count,"pendingValidations":pending_count}),
    )
}
