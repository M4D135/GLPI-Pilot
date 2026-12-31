//! TicketInsightService.ObserveTables and the latest observation per
//! (kind, identity). Preserve a group's first position when replacing it.
use super::*;

const HEADINGS: &[(&str, &[&str])] = &[
    ("identity", &["id", "identifiant"]),
    (
        "title",
        &[
            "titre",
            "title",
            "description",
            "contenu",
            "tache",
            "task",
            "commentaire",
        ],
    ),
    (
        "owner",
        &[
            "responsable",
            "assigne a",
            "assigned to",
            "validateur",
            "approbateur",
            "approver",
        ],
    ),
    ("status", &["statut", "status", "etat"]),
    ("due", &["echeance", "date limite", "due date"]),
    (
        "plannedStart",
        &[
            "debut planifie",
            "date de debut",
            "planned start",
            "start date",
        ],
    ),
    (
        "plannedEnd",
        &["fin planifiee", "date de fin", "planned end", "end date"],
    ),
    (
        "completedAt",
        &["termine le", "date achevement", "completed at"],
    ),
    ("requestedAt", &["date de demande", "requested at"]),
    (
        "waitingStart",
        &["debut de mise en attente", "waiting start"],
    ),
    ("waitingEnd", &["fin de mise en attente", "waiting end"]),
    (
        "waitingReason",
        &[
            "motif de mise en attente",
            "motif attente",
            "waiting reason",
        ],
    ),
];

fn identity(item: &Value) -> String {
    let id = text(item, "identity");
    if !id.is_empty() {
        return id.to_owned();
    }
    [
        "title",
        "date",
        "status",
        "due",
        "plannedStart",
        "plannedEnd",
        "requestedAt",
        "waitingStart",
        "waitingEnd",
    ]
    .map(|k| text(item, k))
    .join("|")
}

fn table(section: &Value, add: &mut impl FnMut(Value)) -> Local<()> {
    let name = norm(&format!(
        "{} {}",
        text(section, "tabName"),
        text(section, "name")
    ));
    let kind = if name.contains("validation") {
        "validation"
    } else if name.contains("tache") || name.contains("task") {
        "task"
    } else if name.contains("attente") || name.contains("waiting") {
        "waiting"
    } else {
        return Ok(());
    };
    let data = &section["data"];
    let headers = list(data, "headers")
        .iter()
        .map(|h| norm(h.as_str().unwrap_or_default()))
        .collect::<Vec<_>>();
    // Ambiguous columns never supply evidence (even if their values agree).
    let columns = HEADINGS
        .iter()
        .filter_map(|&(key, choices)| {
            let mut matched = headers
                .iter()
                .enumerate()
                .filter(|(_, name)| choices.contains(&name.as_str()));
            let index = matched.next()?.0;
            matched.next().is_none().then_some((key, index))
        })
        .collect::<Vec<_>>();
    for raw in list(data, "rows").iter().take(5000) {
        let row = raw.as_array().ok_or(BAD)?;
        let mut item =
            json!({"kind":kind,"sourceSection":section["name"],"observedAt":data["extractedAt"]});
        for &(key, index) in &columns {
            if let Some(value) = row.get(index) {
                item[key] = value.clone();
            }
        }
        if ["title", "identity", "status", "waitingReason"]
            .iter()
            .any(|k| !text(&item, k).is_empty())
        {
            add(item);
        }
    }
    Ok(())
}

pub(in crate::ui::original) fn observations(detail: &Value) -> Local<Vec<Value>> {
    let mut items = Vec::<Value>::new();
    let mut indices = BTreeMap::new();
    let mut add = |item: Value| {
        let key = (text(&item, "kind").to_owned(), identity(&item));
        let next = items.len();
        let index = *indices.entry(key).or_insert(next);
        if index == next {
            items.push(item);
        } else if instant(&item["observedAt"]) > instant(&items[index]["observedAt"]) {
            items[index] = item;
        }
    };
    for observed in list(detail, "observedItems") {
        add(observed.clone());
    }
    for section in list(detail, "sections")
        .iter()
        .filter(|s| s["kind"] == "table")
    {
        table(section, &mut add)?;
    }
    Ok(items)
}
