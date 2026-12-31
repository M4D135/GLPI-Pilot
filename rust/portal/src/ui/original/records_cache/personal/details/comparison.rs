use super::*;
use glpi_pilot::ticket::treatment::contains;
use regex::Regex;
fn clip(raw: &str, n: usize) -> String {
    sections::clip([raw], n).0
}
fn matches_any(raw: &str, terms: &[&str]) -> bool {
    terms.iter().any(|label| contains(raw, label))
}
fn cell(row: &[Value], col: usize) -> &str {
    row[col].as_str().unwrap_or_default()
}
fn extract_versions(evidence: &[String]) -> Vec<String> {
    let re = Regex::new(
        r"(?i)\b(?:(?:windows|office|android|ios|macos|chrome|firefox|ubuntu|debian|glpi|outlook|teams|excel|word)\s+(?:server\s+)?(?:v(?:ersion)?\s*)?|(?:version|build|release|v)\s*[:=.-]?\s*)\d{1,5}(?:[.]\d{1,6}){0,4}(?:\s*(?:h\d|r\d|sp\d|\d{2}h\d))?\b",
    );
    let Ok(re) = re else { return Vec::new() };
    let mut seen: Vec<String> = Vec::new();
    let mut out: Vec<String> = Vec::new();
    for text in evidence {
        for m in re.find_iter(&clip(text, 6000)) {
            let value = m.as_str().to_owned();
            if !seen.iter().any(|s| s.eq_ignore_ascii_case(&value)) {
                seen.push(value.clone());
                out.push(value);
                if out.len() == 12 {
                    return out;
                }
            }
        }
    }
    out
}

fn side(work: &Work<'_>, record: &Value, details: &Value) -> Local<Value> {
    if work.file.is_some_and(|f| f.cached) {
        opening::verified(work.settings, record)
            .map_err(|_| "Le ticket n’appartient pas à l’installation de cette copie locale.")?;
    } else {
        adapters::reference::installation(record, work.settings)?;
    }
    let detail = body(record, details)?;
    if detail.is_null() {
        return Err(NOT_READ);
    }
    let mut fields = Vec::<&[Value]>::new();
    let mut timeline = Vec::<&[Value]>::new();
    for section in list(detail, "sections") {
        for raw in list(&section["data"], "rows") {
            let row = raw.as_array().ok_or(BAD)?.as_slice();
            match text(section, "kind") {
                "fields" if row.len() >= 2 => fields.push(row),
                "timeline" if row.len() >= 4 => timeline.push(row),
                _ => (),
            }
        }
    }
    let field_names = |labels: &[&str]| {
        fields
            .iter()
            .filter(|r| matches_any(cell(r, 0), labels))
            .take(8)
            .map(|r| clip(&format!("{} · {}", cell(r, 0), cell(r, 1)), 500))
            .collect::<Vec<_>>()
            .join("\n")
    };
    timeline
        .sort_by_cached_key(|row| std::cmp::Reverse(glpi_pilot::history::parse_date(cell(row, 1))));
    let entries = |labels: &[&str]| {
        timeline
            .iter()
            .filter(|r| matches_any(cell(r, 0), labels))
            .take(4)
            .map(|row| {
                let visibility = sections::page::audience(row);
                let mut line = cell(row, 1).to_owned();
                if !visibility.is_empty() {
                    line.push_str(" · ");
                    line.push_str(visibility);
                }
                clip(&format!("{line} · {}", cell(row, 3)), 800)
            })
            .collect::<Vec<_>>()
            .join("\n")
    };
    let mut evidence = vec![text(detail, "title").to_owned()];
    evidence.extend(
        fields
            .iter()
            .filter(|r| matches_any(cell(r, 0), &["description", "version", "logiciel"]))
            .map(|r| format!("{} {}", cell(r, 0), cell(r, 1))),
    );
    let documents = list(detail, "observedItems")
        .iter()
        .filter(|i| i["kind"] == "document")
        .take(20)
        .map(|i| {
            clip(
                &format!("{} · {}", text(i, "title"), text(i, "sourceSection")),
                300,
            )
        })
        .collect::<Vec<_>>()
        .join("\n");
    Ok(
        json!({"id":record["id"],"title":detail["title"],"readAt":detail["readAt"],
      "versions":extract_versions(&evidence).join("\n"),"product":field_names(&["produit","logiciel","matériel","version","catégorie","product","software"]),
      "symptoms":field_names(&["description","symptôme"]),"actions":entries(&["suivi","tâche","followup","task"]),
      "result":entries(&["solution"]),"updated":field_names(&["mise à jour","modification","last update"]),"documents":documents}),
    )
}
pub(super) fn compare(
    work: &Work<'_>,
    first: &Value,
    a: &Value,
    doc: &Value,
    details: &Value,
) -> Local<Value> {
    let other = if a["otherKey"].is_null() {
        ""
    } else {
        field(a, "otherKey", 2048, "Champ texte invalide : otherKey")?
    };
    let open = list(doc, "openTicketKeys");
    if first["key"] == other || !open.contains(&first["key"]) || !open.iter().any(|k| k == other) {
        return Err(CHOOSE);
    }
    let second = list(doc, "tickets")
        .iter()
        .find(|t| t["key"] == other)
        .ok_or(MISSING)?;
    let left = side(work, first, details)?;
    Ok(json!({"left":left,"right":side(work,second,details)?}))
}
