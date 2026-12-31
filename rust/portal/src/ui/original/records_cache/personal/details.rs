//! Read-only projections of private ticket copies. The only possible clipboard
//! operation is performed by the host after confirmation and a final scope check.
use super::*;
use glpi_pilot::observations::Link;
use url::Url;
mod comparison;
#[cfg(test)]
mod tests;

const WRONG: &str = "L’identité de la fiche ne correspond pas à ce ticket.";
const UNRELATED: &str =
    "Le lien ne correspond pas à une référence de consultation de cette installation.";
const STALE: &str = "La fiche a changé ; actualisez les relations et documents.";
const CHOOSE: &str = "Choisissez deux tickets ouverts récemment.";

fn text<'a>(v: &'a Value, k: &str) -> &'a str {
    v[k].as_str().unwrap_or_default()
}
fn list<'a>(v: &'a Value, k: &str) -> &'a [Value] {
    v[k].as_array().map_or(&[], Vec::as_slice)
}
fn id(raw: &str) -> bool {
    (1..=20).contains(&raw.len())
        && raw.bytes().all(|b| b.is_ascii_digit())
        && raw.bytes().any(|b| b != b'0')
}

pub(super) fn validated(ticket: &Value, item: &Value) -> Local<Url> {
    let address = |data: &Value| {
        let raw = text(data, "url");
        if raw.chars().any(|c| c.is_control() || c == '\\') {
            return Err(UNRELATED);
        }
        Url::parse(raw)
            .ok()
            .filter(|url| {
                matches!(url.scheme(), "https" | "http")
                    && url.username().is_empty()
                    && url.password().is_none()
            })
            .ok_or(UNRELATED)
    };
    let source = address(ticket)?;
    let target = address(item)?;
    if source.origin() != target.origin()
        || target.fragment().is_some()
        || !id(text(ticket, "id"))
        || !id(text(item, "identity"))
    {
        return Err(UNRELATED);
    }
    let base = source
        .path()
        .strip_suffix("/front/ticket.form.php")
        .ok_or("Installation GLPI inconnue.")?;
    target
        .query()
        .filter(|q| !q.starts_with('?') && !q.split('&').any(str::is_empty))
        .ok_or("Le lien contient des paramètres incomplets.")?;
    let mut keys = BTreeSet::new();
    if target.query_pairs().any(|(k, _)| !keys.insert(k)) {
        return Err("Le lien contient des paramètres ambigus.");
    }
    let document = item["kind"] == "document";
    let (resource, route, error) = if document {
        (
            "document",
            "document.send.php".into(),
            "Le lien de document n’est pas un téléchargement GLPI associé à cette fiche.",
        )
    } else {
        let kind = text(item, "relatedType");
        let reason = "La relation ne désigne pas une fiche GLPI de consultation reconnue.";
        if item["kind"] != "relation" || kind == "document" {
            return Err(reason);
        }
        (kind, format!("{kind}.form.php"), reason)
    };
    let link: Link = serde_json::from_value(
        json!({"ticket":ticket["id"],"identity":item["identity"],"resource":resource,
        "requireTicket":false,"pathMatches":target.path()==format!("{base}/front/{route}"),
        "parameters":target.query_pairs().collect::<Vec<_>>()}),
    )
    .map_err(|_| error)?;
    link.allowed().then_some(target).ok_or(error)
}

pub(super) fn current(a: &Value, detail: &Value, stale: &'static str) -> Local<()> {
    if a.get("readAt").is_none() {
        return Ok(());
    }
    if a["readAt"].is_null() {
        return Err(stale);
    }
    let raw = field(a, "readAt", 80, "Champ texte invalide : readAt")?;
    if raw.is_empty() {
        return Err(stale);
    }
    let stamp = sections::dates::timestamp(raw).ok_or("Date invalide : readAt")?;
    if Some(stamp) != instant(&detail["readAt"]) {
        return Err(stale);
    }
    Ok(())
}

fn rows(detail: &Value, kind: &str, page: usize, size: usize) -> (usize, Vec<Value>) {
    let mut total = 0usize;
    let mut result = Vec::new();
    for (index, item) in list(detail, "observedItems")
        .iter()
        .enumerate()
        .filter(|(_, r)| r["kind"] == kind)
    {
        total += 1;
        if total <= page * size || result.len() >= size {
            continue;
        }
        let reason = validated(&detail["ticket"], item).err().unwrap_or_default();
        let mut row = select(
            item,
            &["kind", "identity", "relatedType", "url", "sourceSection"],
        );
        row["index"] = json!(index);
        row["title"] = json!(sections::clip([text(item, "title")], 2000).0);
        row["observedAt"] = if item["observedAt"].is_null() {
            detail["readAt"].clone()
        } else {
            item["observedAt"].clone()
        };
        row["allowed"] = json!(reason.is_empty());
        row["reason"] = json!(reason);
        result.push(row);
    }
    (total, result)
}
fn links(a: &Value, detail: &Value) -> Local<Value> {
    let kind = if a["kind"].is_null() {
        ""
    } else {
        field(a, "kind", 30, "Champ texte invalide : kind")?
    };
    if !matches!(kind, "relation" | "document") {
        return Err("Type de lien inconnu.");
    }
    current(a, detail, STALE)?;
    let number = |key: &str, default: usize, min: usize, max: usize, error| {
        a.get(key).map_or(Ok(default), |v| {
            v.as_u64()
                .and_then(|n| usize::try_from(n).ok())
                .filter(|n| (min..=max).contains(n))
                .ok_or(error)
        })
    };
    let page = number("page", 0, 0, 100000, "Valeur numérique hors limites : page")?;
    let size = number(
        "pageSize",
        50,
        1,
        100,
        "Valeur numérique hors limites : pageSize",
    )?;
    let (total, rows) = rows(detail, kind, page, size);
    Ok(json!({"total":total,"page":page,"pageSize":size,"readAt":detail["readAt"],"rows":rows}))
}
fn handover(record: &Value, detail: &Value) -> Local<String> {
    use std::fmt::Write as _;
    let mut out = String::new();
    let mut line = |s: &str| {
        out.push_str(s);
        out.push_str("\r\n")
    };
    line(&format!("PASSATION · Ticket {}", text(record, "id")));
    line(text(record, "title"));
    line(text(record, "url"));
    line("");
    line("Notes personnelles");
    let notes = text(record, "notes");
    line(if notes.is_empty() {
        "À compléter"
    } else {
        notes
    });
    line("");
    line("Prochaines actions personnelles");
    let checks = list(record, "checklist");
    for task in checks {
        line(&format!(
            "{}{}",
            if task["done"] == true { "[x] " } else { "[ ] " },
            text(task, "text")
        ))
    }
    if checks.is_empty() {
        line("À compléter")
    }
    for (key, caption) in [
        ("reminderAt", "Rappel personnel"),
        ("snoozedUntil", "Report personnel jusqu’au"),
    ] {
        if let Some(at) = instant(&record[key]) {
            let at = crate::schedule::local_time(at.timestamp()).ok_or(BAD)?;
            let suffix = if key == "snoozedUntil" {
                format!(" · {}", text(record, "snoozeReason"))
            } else {
                String::new()
            };
            line(&format!(
                "{caption} : {}{suffix}",
                at.format("%d/%m/%Y %H:%M")
            ));
        }
    }
    if !detail.is_null() {
        line("");
        line("Éléments lus dans GLPI");
        for [label, value] in opening::summary::treatment_summary(detail)? {
            line(&format!("{label}\n{value}\n"));
        }
    }
    write!(out,"\r\nResponsable de la prochaine action : à préciser\r\nLes notes, rappels et listes personnels ne sont pas publiés dans GLPI.\r\n").map_err(|_|BAD)?;
    Ok(out)
}

fn body<'a>(record: &Value, details: &'a Value) -> Local<&'a Value> {
    let detail = &details[text(record, "key")];
    if !detail.is_null()
        && (detail["ticket"]["id"] != record["id"] || detail["ticket"]["url"] != record["url"])
    {
        return Err(WRONG);
    }
    Ok(detail)
}
pub(super) fn request(
    work: &Work<'_>,
    op: &str,
    a: &Value,
    doc: &Value,
    details: &Value,
) -> Local<Value> {
    if work.role == Role::User {
        return Err(DENIED);
    }
    if work
        .file
        .is_some_and(|f| !f.cached && !f.test_mode && f.browser.is_none())
    {
        return Err(FILE_DETAIL);
    }
    if a["ticketKey"].is_null() {
        return Err(MISSING);
    }
    let record = &doc["tickets"][index(doc, a)?];
    if op == "workplace.ticket.compare" {
        return comparison::compare(work, record, a, doc, details);
    }
    let detail = body(record, details)?;
    if op == "workplace.ticket.handover" {
        let text = handover(record, detail)?;
        if a.get("copy").is_some_and(|v| !v.is_boolean()) {
            return Err("Choix invalide : copy");
        }
        return Ok(json!({"text":text}));
    }
    if detail.is_null() {
        return Err(NOT_READ);
    }
    if op == "workplace.ticket.links" {
        return links(a, detail);
    }
    if op != "workplace.ticket.insights" {
        return Err(BAD);
    }
    let (relation_total, relations) = rows(detail, "relation", 0, 50);
    let (document_total, documents) = rows(detail, "document", 0, 50);
    Ok(
        json!({"report":opening::summary::report(detail,work.now)?,"readAt":detail["readAt"],
      "relations":relations,"documents":documents,"relationTotal":relation_total,"documentTotal":document_total}),
    )
}
