//! Simulation wiring for workplace ticket list, links, insights, intelligence,
//! comparison, handover and recurrence against the seeded Demo table.
use super::{BAD, Demo, Local, time};
use glpi_pilot::ticket::treatment;
use serde_json::{Value, json};
use std::collections::BTreeSet;

pub(in crate::ui::original) const OPS: &[&str] = &[
    "workplace.ticket.list",
    "workplace.ticket.links",
    "workplace.document.download",
    "workplace.relation.open",
    "workplace.ticket.intelligence",
    "workplace.ticket.insights",
    "workplace.ticket.compare",
    "workplace.ticket.handover",
    "workplace.ticket.recurrence",
];

const STALE_REVISION: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";
const STALE_LINKS: &str = "La fiche a changé ; actualisez les relations et documents.";
const BAD_LINK_KIND: &str = "Type de lien inconnu.";
const BAD_COMPARE: &str = "Choisissez deux tickets ouverts récemment.";
const NO_CLIPBOARD: &str =
    "La copie vers le presse-papiers n’est pas disponible dans cette simulation.";
const BAD_EQUIPMENT_COL: &str = "Colonne équipement introuvable dans le relevé.";
const SIMULATION_SOURCE_URL: &str = "https://simulation.glpi-pilot.invalid/front/ticket.php";

fn opt_text<'a>(a: &'a Value, key: &str, max_utf16: usize) -> Local<&'a str> {
    match a.get(key) {
        None | Some(Value::Null) => Ok(""),
        Some(Value::String(s)) if s.encode_utf16().count() <= max_utf16 => Ok(s.trim()),
        _ => Err(BAD),
    }
}

fn opt_flag(a: &Value, key: &str) -> Local<bool> {
    match a.get(key) {
        None | Some(Value::Null) => Ok(false),
        Some(Value::Bool(b)) => Ok(*b),
        _ => Err(BAD),
    }
}

fn opt_usize(a: &Value, key: &str, default: usize, min: usize, max: usize) -> Local<usize> {
    match a.get(key) {
        None | Some(Value::Null) => Ok(default),
        Some(v) => {
            let n = usize::try_from(v.as_u64().ok_or(BAD)?).map_err(|_| BAD)?;
            if (min..=max).contains(&n) {
                Ok(n)
            } else {
                Err(BAD)
            }
        }
    }
}

fn check_revision(a: &Value, rev: u64) -> Local<()> {
    match a.get("revision").and_then(Value::as_u64) {
        Some(r) if r == rev => Ok(()),
        _ => Err(STALE_REVISION),
    }
}

fn clip(s: &str, max_chars: usize) -> String {
    let mut out = String::new();
    for (n, ch) in s.chars().enumerate() {
        if n == max_chars {
            break;
        }
        out.push(ch);
    }
    out
}

fn matches_all_words(fields: &[&str], query: &str) -> bool {
    let words: Vec<&str> = query.split_whitespace().collect();
    if words.is_empty() {
        return true;
    }
    words
        .iter()
        .all(|w| fields.iter().any(|f| treatment::contains(f, w)))
}

fn significant_words(text: &str) -> BTreeSet<String> {
    text.split(|c: char| !c.is_alphanumeric())
        .map(str::to_lowercase)
        .filter(|w| w.chars().count() >= 4 && !w.chars().all(|c| c.is_ascii_digit()))
        .collect()
}

fn extract_versions<'a>(texts: impl IntoIterator<Item = &'a str>) -> Vec<String> {
    const PREFIXES: &[&str] = &[
        "windows", "office", "android", "ios", "macos", "chrome", "firefox", "ubuntu", "debian",
        "glpi", "outlook", "teams", "excel", "word", "version", "build", "release", "v",
    ];
    let mut seen = BTreeSet::new();
    let mut out = Vec::new();
    for raw in texts {
        let clipped = clip(raw, 6000);
        let tokens: Vec<&str> = clipped
            .split(|c: char| c.is_whitespace() || matches!(c, ',' | ';' | '(' | ')' | '[' | ']'))
            .filter(|t| !t.is_empty())
            .collect();
        for (idx, tok) in tokens.iter().enumerate() {
            let low = tok.trim_end_matches([':', '=', '.', '-']).to_lowercase();
            let candidate = if PREFIXES.contains(&low.as_str()) {
                let next_idx = if low == "windows"
                    && tokens
                        .get(idx + 1)
                        .is_some_and(|n| n.eq_ignore_ascii_case("server"))
                {
                    idx + 2
                } else {
                    idx + 1
                };
                tokens.get(next_idx).and_then(|v| {
                    let clean = v
                        .trim_start_matches([':', '=', '.', '-'])
                        .trim_end_matches('.');
                    is_version_token(clean).then(|| {
                        if next_idx == idx + 2 {
                            format!("{tok} {} {clean}", tokens[idx + 1])
                        } else {
                            format!("{tok} {clean}")
                        }
                    })
                })
            } else if let Some(rest) = low.strip_prefix('v') {
                is_version_token(rest).then(|| (*tok).to_string())
            } else {
                None
            };
            if let Some(found) = candidate
                && seen.insert(found.to_lowercase())
            {
                out.push(found);
                if out.len() == 12 {
                    return out;
                }
            }
        }
    }
    out
}

fn is_version_token(s: &str) -> bool {
    if s.is_empty() || !s.as_bytes()[0].is_ascii_digit() {
        return false;
    }
    let parts: Vec<&str> = s.split('.').collect();
    if parts.is_empty() || parts.len() > 5 {
        return false;
    }
    parts
        .iter()
        .all(|p| !p.is_empty() && p.len() <= 6 && p.bytes().all(|b| b.is_ascii_digit()))
}

impl Demo {
    pub(in crate::ui::original) fn poste(&mut self, op: &str, a: &Value, rev: u64) -> Local<Value> {
        if a.get("revision").is_some_and(|r| r != rev) {
            return Err(STALE_REVISION);
        }
        match op {
            "workplace.ticket.list" => self.poste_list(a, rev),
            "workplace.ticket.links" => self.poste_links(a, rev),
            "workplace.relation.open" | "workplace.document.download" => {
                let i = self.opened_index(a)?;
                let stamp = self.read_stamp(i, rev)?;
                if a.get("readAt").is_some_and(|v| v != &stamp) {
                    return Err(STALE_LINKS);
                }
                let index = a["index"].as_u64().ok_or(BAD)?;
                let entries = self.observed_links(i, &stamp);
                let item = entries
                    .get(usize::try_from(index).map_err(|_| BAD)?)
                    .ok_or(BAD)?;
                match (op, item["kind"].as_str()) {
                    ("workplace.relation.open", Some("relation")) => {
                        let row = self
                            .table
                            .rows()
                            .iter()
                            .position(|row| item["identity"] == row[0])
                            .ok_or(BAD)?;
                        self.ticket_op(
                            "workplace.ticket.open",
                            &json!({"revision":rev,"rowIndex":row}),
                            rev,
                        )?;
                        Ok(json!({"ticketKey":self.key(row),"external":false,"simulated":true}))
                    }
                    ("workplace.document.download", Some("document")) => {
                        let r = &self.table.rows()[i];
                        let mut out = format!(
                            "SIMULATION LOCALE · export de la copie importée, aucun document GLPI téléchargé\n\n{}",
                            r[1]
                        );
                        for section in self.sections(i)? {
                            out.push_str("\n\n");
                            out.push_str(&section.name);
                            for line in section.rows {
                                out.push('\n');
                                out.push_str(&line.join(" : "));
                            }
                        }
                        Ok(json!({"_text":out,"name":format!("Simulation-Ticket-{}.txt",r[0])}))
                    }
                    _ => Err(BAD_LINK_KIND),
                }
            }
            "workplace.ticket.intelligence" => self.poste_intelligence(a, rev),
            "workplace.ticket.insights" => self.poste_insights(a, rev),
            "workplace.ticket.compare" => self.poste_compare(a, rev),
            "workplace.ticket.handover" => self.poste_handover(a, rev),
            "workplace.ticket.recurrence" => self.poste_recurrence(a, rev),
            _ => Err(BAD),
        }
    }

    fn read_stamp(&mut self, i: usize, rev: u64) -> Local<String> {
        let key = self.key(i);
        let view = self.ticket_op("workplace.ticket.read", &json!({ "ticketKey": key }), rev)?;
        view["readAt"].as_str().map(str::to_owned).ok_or(BAD)
    }

    fn observed_links(&self, i: usize, read_at: &str) -> Vec<Value> {
        let rows = self.table.rows();
        let id = &rows[i][0];
        let mut items = vec![json!({
            "index": 0,
            "kind": "document",
            "identity": "1",
            "title": "Export texte de cette fiche locale (simulation)",
            "relatedType": "",
            "url": format!("https://simulation.glpi-pilot.invalid/front/document.send.php?docid=1&tickets_id={id}"),
            "sourceSection": "Outils locaux de simulation",
            "observedAt": read_at,
            "allowed": true,
            "reason": ""
        })];
        if rows.len() > 1 {
            let next = (i + 1) % rows.len();
            let next_id = &rows[next][0];
            items.push(json!({
                "index": 1,
                "kind": "relation",
                "identity": next_id,
                "title": format!("Exemple de navigation locale vers la ligne {}", next + 1),
                "relatedType": "ticket",
                "url": format!("https://simulation.glpi-pilot.invalid/front/ticket.form.php?id={next_id}"),
                "sourceSection": "Exemple de simulation · aucune relation GLPI attestée",
                "observedAt": read_at,
                "allowed": true,
                "reason": ""
            }));
        }
        items
    }

    fn poste_list(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let search = opt_text(a, "search", 300)?;
        let page = opt_usize(a, "page", 0, 0, 100_000)?;
        let size = opt_usize(a, "pageSize", 50, 1, 100)?;
        if opt_flag(a, "saved")? {
            // workplace.get preserves pinned-first then most-recently-opened order.
            let state = self.ticket_op("workplace.get", &json!({}), rev)?;
            let ordered = state["tickets"].as_array().ok_or(BAD)?;
            let mut found = Vec::new();
            for entry in ordered {
                let key = entry["key"].as_str().ok_or(BAD)?;
                let Some((&idx, personal)) = self
                    .reader
                    .personal
                    .iter()
                    .find(|(idx, _)| self.key(**idx) == key)
                else {
                    continue;
                };
                let id = personal["id"].as_str().unwrap_or("");
                let title = personal["title"].as_str().unwrap_or("");
                let notes = personal["notes"].as_str().unwrap_or("");
                if matches_all_words(&[id, title, notes], search) {
                    let read_at = self.opened.format("%Y-%m-%dT%H:%M:%S").to_string();
                    found.push(json!({
                        "ticketKey": key,
                        "id": id,
                        "title": title,
                        "status": "État à relire",
                        "pinned": personal["pinned"] == true,
                        "lastReadAt": self.table.rows().get(idx).map(|_| read_at)
                    }));
                }
            }
            let total = found.len();
            let rows: Vec<Value> = found.into_iter().skip(page * size).take(size).collect();
            return Ok(json!({
                "revision": rev,
                "total": total,
                "page": page,
                "pageSize": size,
                "saved": true,
                "rows": rows
            }));
        }
        check_revision(a, rev)?;
        let mut filtered = Vec::new();
        for (i, row) in self.table.rows().iter().enumerate() {
            let cells: Vec<&str> = row.iter().map(String::as_str).collect();
            if matches_all_words(&cells, search) {
                filtered.push(i);
            }
        }
        let total = filtered.len();
        let rows: Vec<Value> = filtered
            .into_iter()
            .skip(page * size)
            .take(size)
            .map(|i| {
                let r = &self.table.rows()[i];
                json!({
                    "rowIndex": i,
                    "id": r[0],
                    "title": r[1],
                    "status": r[2],
                    "assignee": r[7],
                    "due": r[21]
                })
            })
            .collect();
        Ok(json!({
            "revision": rev,
            "total": total,
            "page": page,
            "pageSize": size,
            "saved": false,
            "rows": rows
        }))
    }

    fn poste_links(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let i = self.opened_index(a)?;
        let kind = opt_text(a, "kind", 30)?;
        if !matches!(kind, "relation" | "document") {
            return Err(BAD_LINK_KIND);
        }
        let read_at = self.read_stamp(i, rev)?;
        if let Some(given) = a.get("readAt")
            && given.as_str() != Some(read_at.as_str())
        {
            return Err(STALE_LINKS);
        }
        let page = opt_usize(a, "page", 0, 0, 100_000)?;
        let size = opt_usize(a, "pageSize", 50, 1, 100)?;
        let all: Vec<Value> = self
            .observed_links(i, &read_at)
            .into_iter()
            .filter(|v| v["kind"] == kind)
            .collect();
        let total = all.len();
        let rows: Vec<Value> = all.into_iter().skip(page * size).take(size).collect();
        Ok(json!({
            "total": total,
            "page": page,
            "pageSize": size,
            "readAt": read_at,
            "rows": rows
        }))
    }

    fn poste_insights(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let i = self.opened_index(a)?;
        let read_at = self.read_stamp(i, rev)?;
        let sections = self.sections(i)?;
        let r = &self.table.rows()[i];
        let timeline = &sections[1].rows;
        let followups = timeline
            .iter()
            .filter(|row| {
                treatment::contains(&row[0], "suivi") || treatment::contains(&row[0], "followup")
            })
            .count();
        let tasks = timeline
            .iter()
            .filter(|row| {
                treatment::contains(&row[0], "tâche") || treatment::contains(&row[0], "task")
            })
            .count();
        let active = !matches!(r[2].as_str(), "Résolu" | "Clos");
        let overdue = active && r[2] != "En attente" && time(&r[21]).is_ok_and(|d| d < self.opened);
        let mut warnings = Vec::new();
        if overdue {
            warnings.push("Échéance dépassée dans le relevé de simulation.");
        }
        if active && r[7].is_empty() {
            warnings.push("Aucun technicien attribué dans le relevé.");
        }
        let all = self.observed_links(i, &read_at);
        let relations: Vec<Value> = all
            .iter()
            .filter(|v| v["kind"] == "relation")
            .take(50)
            .cloned()
            .collect();
        let documents: Vec<Value> = all
            .iter()
            .filter(|v| v["kind"] == "document")
            .take(50)
            .cloned()
            .collect();
        let relation_total = all.iter().filter(|v| v["kind"] == "relation").count();
        let document_total = all.iter().filter(|v| v["kind"] == "document").count();
        Ok(json!({
            "report": {
                "status": r[2],
                "priority": r[5],
                "assignee": r[7],
                "group": r[14],
                "category": r[8],
                "location": r[19],
                "openedAt": r[4],
                "updatedAt": r[3],
                "dueAt": r[21],
                "overdue": overdue,
                "followups": followups,
                "tasks": tasks,
                "hasSolution": !r[22].is_empty(),
                "timelineCount": timeline.len(),
                "warnings": warnings
            },
            "readAt": read_at,
            "relations": relations,
            "documents": documents,
            "relationTotal": relation_total,
            "documentTotal": document_total
        }))
    }

    fn compare_side(&mut self, i: usize, rev: u64) -> Local<Value> {
        let read_at = self.read_stamp(i, rev)?;
        let sections = self.sections(i)?;
        let r = &self.table.rows()[i];
        let fields = &sections[0].rows;
        let timeline = &sections[1].rows;
        let pick_fields = |labels: &[&str]| -> String {
            fields
                .iter()
                .filter(|row| {
                    row.len() >= 2 && labels.iter().any(|l| treatment::contains(&row[0], l))
                })
                .take(8)
                .map(|row| clip(&format!("{} · {}", row[0], row[1]), 500))
                .collect::<Vec<_>>()
                .join("\n")
        };
        let pick_entries = |labels: &[&str]| -> String {
            let mut matched: Vec<&Vec<String>> = timeline
                .iter()
                .filter(|row| {
                    row.len() >= 4 && labels.iter().any(|l| treatment::contains(&row[0], l))
                })
                .collect();
            matched.sort_by(|a, b| {
                let da = time(&a[1]).ok();
                let db = time(&b[1]).ok();
                db.cmp(&da)
            });
            matched
                .into_iter()
                .take(4)
                .map(|row| clip(&format!("{} · {}", row[1], row[3]), 800))
                .collect::<Vec<_>>()
                .join("\n")
        };
        let mut evidence: Vec<String> = vec![r[1].clone()];
        for row in fields {
            if row.len() >= 2
                && (treatment::contains(&row[0], "description")
                    || treatment::contains(&row[0], "version")
                    || treatment::contains(&row[0], "logiciel"))
            {
                evidence.push(format!("{} {}", row[0], row[1]));
            }
        }
        let versions = extract_versions(evidence.iter().map(String::as_str)).join("\n");
        let documents = self
            .observed_links(i, &read_at)
            .into_iter()
            .filter(|v| v["kind"] == "document")
            .take(20)
            .map(|v| {
                clip(
                    &format!(
                        "{} · {}",
                        v["title"].as_str().unwrap_or(""),
                        v["sourceSection"].as_str().unwrap_or("")
                    ),
                    300,
                )
            })
            .collect::<Vec<_>>()
            .join("\n");
        Ok(json!({
            "id": r[0],
            "title": r[1],
            "readAt": read_at,
            "versions": versions,
            "product": pick_fields(&["produit", "logiciel", "matériel", "version", "catégorie", "product", "software"]),
            "symptoms": pick_fields(&["description", "symptôme"]),
            "actions": pick_entries(&["suivi", "tâche", "followup", "task"]),
            "result": pick_entries(&["solution"]),
            "updated": pick_fields(&["mise à jour", "modification", "last update"]),
            "documents": documents
        }))
    }

    fn poste_compare(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let first = self.opened_index(a).map_err(|_| BAD_COMPARE)?;
        let other_key = opt_text(a, "otherKey", 2048)?;
        let other = self
            .opened_index(&json!({ "ticketKey": other_key }))
            .map_err(|_| BAD_COMPARE)?;
        if first == other {
            return Err(BAD_COMPARE);
        }
        let left = self.compare_side(first, rev)?;
        let right = self.compare_side(other, rev)?;
        Ok(json!({ "left": left, "right": right }))
    }

    fn poste_handover(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let i = self.opened_index(a)?;
        if opt_flag(a, "copy")? {
            return Err(NO_CLIPBOARD);
        }
        let read_at = self.read_stamp(i, rev)?;
        let sections = self.sections(i)?;
        let r = &self.table.rows()[i];
        let personal = self.reader.personal.get(&i).ok_or(BAD)?;
        let mut out = String::new();
        out.push_str("SIMULATION LOCALE · aucune action GLPI\n\n");
        out.push_str(&format!("Ticket #{} · {}\n", r[0], r[1]));
        out.push_str(&format!("Statut : {} · Priorité : {}\n", r[2], r[5]));
        out.push_str(&format!(
            "Technicien : {} · Groupe : {}\n",
            if r[7].is_empty() {
                "Non attribué"
            } else {
                &r[7]
            },
            if r[14].is_empty() { "Aucun" } else { &r[14] }
        ));
        out.push_str(&format!("Catégorie : {} · Lieu : {}\n", r[8], r[19]));
        out.push_str(&format!(
            "Ouverture : {} · Dernière modification : {} · Échéance : {}\n",
            r[4], r[3], r[21]
        ));
        out.push_str(&format!("Observation locale : {read_at}\n"));
        if let Some(notes) = personal["notes"].as_str().filter(|s| !s.trim().is_empty()) {
            out.push_str(&format!("\nNotes personnelles :\n{}\n", notes.trim()));
        }
        if let Some(list) = personal["checklist"].as_array().filter(|l| !l.is_empty()) {
            out.push_str("\nChecklist personnelle :\n");
            for item in list {
                let mark = if item["done"] == true { "[x]" } else { "[ ]" };
                if let Some(label) = item["text"].as_str() {
                    out.push_str(&format!("- {mark} {label}\n"));
                }
            }
        }
        out.push_str("\nÉléments du fichier et des actions locales :\n");
        for row in sections[1].rows.iter().take(6) {
            out.push_str(&format!(
                "- {} · {} · {} : {}\n",
                row[0],
                row[1],
                row[2],
                clip(&row[3], 400)
            ));
        }
        Ok(json!({ "text": out, "simulated": true }))
    }

    fn poste_intelligence(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let i = self.opened_index(a)?;
        let target = &self.table.rows()[i];
        let words = significant_words(&format!("{} {}", target[1], target[18]));
        let extracted_at = self.opened.format("%Y-%m-%dT%H:%M:%S").to_string();
        let mut scored: Vec<(usize, usize, Value)> = Vec::new();
        for (j, row) in self.table.rows().iter().enumerate() {
            if j == i {
                continue;
            }
            let same_category = !target[8].is_empty() && row[8] == target[8];
            let same_site = !target[19].is_empty() && row[19] == target[19];
            let other_words = significant_words(&format!("{} {}", row[1], row[18]));
            let shared: Vec<&String> = words.intersection(&other_words).take(5).collect();
            let score = usize::from(same_category) * 3 + usize::from(same_site) * 2 + shared.len();
            if score == 0 {
                continue;
            }
            let mut relation = Vec::new();
            let mut evidence = Vec::new();
            if same_category {
                relation.push("Même catégorie");
                evidence.push(format!("Catégorie : {}", row[8]));
            }
            if same_site {
                relation.push("Même lieu");
                evidence.push(format!("Lieu : {}", row[19]));
            }
            if !shared.is_empty() {
                relation.push("Mots communs");
                evidence.push(format!(
                    "Termes : {}",
                    shared
                        .iter()
                        .map(|s| s.as_str())
                        .collect::<Vec<_>>()
                        .join(", ")
                ));
            }
            let has_solution = !row[22].is_empty();
            let observed = if !row[20].is_empty() {
                time(&row[20])
                    .map(|d| d.format("%Y-%m-%dT%H:%M:%S").to_string())
                    .unwrap_or_else(|_| extracted_at.clone())
            } else {
                extracted_at.clone()
            };
            scored.push((
                score,
                j,
                json!({
                    "id": row[0],
                    "sourceIndex": j,
                    "title": row[1],
                    "relationship": relation.join(" · "),
                    "evidence": evidence.join(" · "),
                    "hasSolution": has_solution,
                    "solution": row[22],
                    "solutionSource": if has_solution { "Champ Solution du relevé" } else { "Aucune solution recueillie" },
                    "observedAt": observed
                }),
            ));
        }
        scored.sort_by(|a, b| b.0.cmp(&a.0).then_with(|| a.1.cmp(&b.1)));
        let related: Vec<Value> = scored.into_iter().take(25).map(|(_, _, v)| v).collect();
        let compared = self.table.rows().len().saturating_sub(1);
        Ok(json!({
            "revision": rev,
            "available": true,
            "message": format!("Rapprochement local sur {compared} autres lignes du relevé de démonstration."),
            "related": related,
            "comparedRows": compared,
            "extractedAt": extracted_at,
            "sourceUrl": SIMULATION_SOURCE_URL
        }))
    }

    fn poste_recurrence(&mut self, a: &Value, _rev: u64) -> Local<Value> {
        let i = self.opened_index(a)?;
        let requested_col = opt_text(a, "equipmentColumn", 500)?;
        let col_index = if requested_col.is_empty() {
            None
        } else {
            Some(
                self.table
                    .headers
                    .iter()
                    .position(|h| h.eq_ignore_ascii_case(requested_col))
                    .ok_or(BAD_EQUIPMENT_COL)?,
            )
        };
        let target = &self.table.rows()[i];
        let mut incidents = Vec::new();
        for row in self.table.rows() {
            let (matched, equipment, evidence) = if let Some(col) = col_index {
                let wanted = target[col].trim();
                let current = row[col].trim();
                (
                    !wanted.is_empty() && current.eq_ignore_ascii_case(wanted),
                    current.to_string(),
                    format!("Colonne « {} » : {}", self.table.headers[col], current),
                )
            } else {
                let same_site = !target[19].is_empty() && row[19] == target[19];
                let same_cat = !target[8].is_empty() && row[8] == target[8];
                (
                    same_site && same_cat,
                    row[19].clone(),
                    format!("Lieu : {} · Catégorie : {}", row[19], row[8]),
                )
            };
            if !matched {
                continue;
            }
            let opened = time(&row[4])
                .map(|d| d.format("%Y-%m-%dT%H:%M:%S").to_string())
                .unwrap_or_else(|_| row[4].clone());
            let updated = time(&row[3])
                .map(|d| d.format("%Y-%m-%dT%H:%M:%S").to_string())
                .unwrap_or_else(|_| row[3].clone());
            incidents.push(json!({
                "id": row[0],
                "title": row[1],
                "equipment": equipment,
                "category": row[8],
                "observations": 1,
                "firstSeen": opened,
                "lastSeen": updated,
                "evidence": evidence
            }));
        }
        let warnings = vec![
            "Simulation locale : analyse limitée au relevé courant (aucune archive historique chargée).".to_string(),
        ];
        let summary = format!(
            "{} incident(s) regroupé(s) dans le relevé courant de démonstration.",
            incidents.len()
        );
        Ok(json!({
            "result": {
                "summary": summary,
                "incidents": incidents
            },
            "warnings": warnings,
            "headers": self.table.headers
        }))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn demo() -> Demo {
        Demo::at(Value::Null, time("01/03/2024 08:00").unwrap()).unwrap()
    }

    fn open(d: &mut Demo, row: usize, rev: u64) -> String {
        d.ticket_op(
            "workplace.ticket.open",
            &json!({ "rowIndex": row, "revision": rev }),
            rev,
        )
        .unwrap()["personal"]["key"]
            .as_str()
            .unwrap()
            .to_owned()
    }

    #[test]
    fn list_checks_revision_paginates_and_orders_saved_dossiers() {
        let mut d = demo();
        assert_eq!(
            d.poste("workplace.ticket.list", &json!({ "revision": 6 }), 7)
                .unwrap_err(),
            STALE_REVISION
        );
        let page0 = d
            .poste(
                "workplace.ticket.list",
                &json!({ "revision": 7, "page": 0, "pageSize": 10 }),
                7,
            )
            .unwrap();
        assert_eq!(page0["total"], 60);
        assert_eq!(page0["rows"].as_array().unwrap().len(), 10);
        assert_eq!(page0["rows"][0]["rowIndex"], 0);

        let k0 = open(&mut d, 0, 7);
        let k1 = open(&mut d, 1, 7);
        d.ticket_op(
            "workplace.personal.save",
            &json!({ "ticketKey": k0, "notes": "note-alpha", "pinned": true }),
            7,
        )
        .unwrap();
        let saved = d
            .poste("workplace.ticket.list", &json!({ "saved": true }), 7)
            .unwrap();
        assert_eq!(saved["saved"], true);
        assert_eq!(saved["total"], 2);
        assert_eq!(saved["rows"][0]["ticketKey"], k0);
        assert_eq!(saved["rows"][1]["ticketKey"], k1);

        let hit = d
            .poste(
                "workplace.ticket.list",
                &json!({ "saved": true, "search": "note-alpha" }),
                7,
            )
            .unwrap();
        assert_eq!(hit["total"], 1);
        assert_eq!(hit["rows"][0]["ticketKey"], k0);
    }

    #[test]
    fn links_and_insights_validate_kind_read_at_and_open_state() {
        let mut d = demo();
        assert!(
            d.poste(
                "workplace.ticket.links",
                &json!({ "ticketKey": d.key(0), "kind": "document" }),
                7
            )
            .is_err()
        );
        let key = open(&mut d, 0, 7);
        let docs = d
            .poste(
                "workplace.ticket.links",
                &json!({ "ticketKey": key, "kind": "document" }),
                7,
            )
            .unwrap();
        assert_eq!(docs["total"], 1);
        assert_eq!(docs["rows"][0]["kind"], "document");
        let read_at = docs["readAt"].as_str().unwrap().to_owned();
        let rels = d
            .poste(
                "workplace.ticket.links",
                &json!({ "ticketKey": key, "kind": "relation", "readAt": read_at }),
                7,
            )
            .unwrap();
        assert_eq!(rels["total"], 1);
        assert_eq!(rels["rows"][0]["relatedType"], "ticket");
        assert_eq!(
            d.poste(
                "workplace.ticket.links",
                &json!({ "ticketKey": key, "kind": "other" }),
                7
            )
            .unwrap_err(),
            BAD_LINK_KIND
        );
        assert_eq!(
            d.poste(
                "workplace.ticket.links",
                &json!({ "ticketKey": key, "kind": "document", "readAt": "2000-01-01T00:00:00" }),
                7
            )
            .unwrap_err(),
            STALE_LINKS
        );
        let insights = d
            .poste("workplace.ticket.insights", &json!({ "ticketKey": key }), 7)
            .unwrap();
        assert_eq!(insights["documentTotal"], 1);
        assert_eq!(insights["relationTotal"], 1);
        let mut query = json!({"ticketKey":key,"readAt":read_at,"index":0});
        assert!(d.poste("workplace.relation.open", &query, 7).is_err());
        let doc = d.poste("workplace.document.download", &query, 7).unwrap();
        assert!(
            doc["_text"]
                .as_str()
                .unwrap()
                .starts_with("SIMULATION LOCALE")
        );
        query["index"] = json!(1);
        assert!(d.poste("workplace.document.download", &query, 7).is_err());
        let other = d.poste("workplace.relation.open", &query, 7).unwrap();
        assert_eq!(other["ticketKey"], d.key(1));
        query["readAt"] = json!("périmé");
        assert_eq!(
            d.poste("workplace.relation.open", &query, 7).unwrap_err(),
            STALE_LINKS
        );
        assert!(insights["report"]["timelineCount"].as_u64().unwrap() >= 3);
    }

    #[test]
    fn compare_requires_two_distinct_open_tickets() {
        let mut d = demo();
        let k0 = open(&mut d, 0, 7);
        assert_eq!(
            d.poste(
                "workplace.ticket.compare",
                &json!({ "ticketKey": k0, "otherKey": k0 }),
                7
            )
            .unwrap_err(),
            BAD_COMPARE
        );
        assert_eq!(
            d.poste(
                "workplace.ticket.compare",
                &json!({ "ticketKey": k0, "otherKey": d.key(1) }),
                7
            )
            .unwrap_err(),
            BAD_COMPARE
        );
        let k1 = open(&mut d, 1, 7);
        let cmp = d
            .poste(
                "workplace.ticket.compare",
                &json!({ "ticketKey": k0, "otherKey": k1 }),
                7,
            )
            .unwrap();
        assert_eq!(cmp["left"]["id"], "1");
        assert_eq!(cmp["right"]["id"], "2");
        assert!(!cmp["left"]["actions"].as_str().unwrap().is_empty());
        assert!(!cmp["left"]["documents"].as_str().unwrap().is_empty());
    }

    #[test]
    fn handover_refuses_clipboard_and_renders_real_ticket_data() {
        let mut d = demo();
        let k0 = open(&mut d, 0, 7);
        d.ticket_op(
            "workplace.personal.save",
            &json!({ "ticketKey": k0, "notes": "Vérifier câble secteur" }),
            7,
        )
        .unwrap();
        assert_eq!(
            d.poste(
                "workplace.ticket.handover",
                &json!({ "ticketKey": k0, "copy": true }),
                7
            )
            .unwrap_err(),
            NO_CLIPBOARD
        );
        let res = d
            .poste("workplace.ticket.handover", &json!({ "ticketKey": k0 }), 7)
            .unwrap();
        let text = res["text"].as_str().unwrap();
        assert!(text.contains("SIMULATION LOCALE"));
        assert!(text.contains("Ticket #1"));
        assert!(text.contains("Vérifier câble secteur"));
    }

    #[test]
    fn intelligence_and_recurrence_use_real_rows_and_reject_unknown_column() {
        let mut d = demo();
        let k0 = open(&mut d, 0, 7);
        let intel = d
            .poste(
                "workplace.ticket.intelligence",
                &json!({ "ticketKey": k0 }),
                7,
            )
            .unwrap();
        assert_eq!(intel["revision"], 7);
        assert_eq!(intel["comparedRows"], 59);
        let related = intel["related"].as_array().unwrap();
        assert!(!related.is_empty());
        assert!(related.iter().all(|r| r["sourceIndex"] != 0));

        let rec = d
            .poste(
                "workplace.ticket.recurrence",
                &json!({ "ticketKey": k0, "equipmentColumn": "Lieu" }),
                7,
            )
            .unwrap();
        assert!(!rec["result"]["incidents"].as_array().unwrap().is_empty());
        assert_eq!(rec["headers"].as_array().unwrap().len(), 23);
        assert_eq!(
            d.poste(
                "workplace.ticket.recurrence",
                &json!({ "ticketKey": k0, "equipmentColumn": "ColonneInexistante" }),
                7
            )
            .unwrap_err(),
            BAD_EQUIPMENT_COL
        );
        assert!(d.poste("workplace.ticket.unknown", &json!({}), 7).is_err());
    }
}
