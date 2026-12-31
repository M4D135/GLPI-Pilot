use super::*;
const SELECT: &str = "Sélectionnez de 1 à 500 lignes existantes.";
const STALE: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";
const FULL: &str = "L’espace personnel contient déjà 500 tickets conservés. Retirez un dossier avant d’en ajouter un.";
const DIGITS: &str = "L’identifiant du ticket doit contenir uniquement des chiffres et être strictement positif. Aucun numéro n’est déduit d’un titre.";

// A legacy local HTTP list can identify a dossier. No transport is opened
// here. The online reader independently requires a configured HTTPS Site.
pub(super) fn address(
    file: &LocalFileState,
    settings: &Value,
    id: &str,
) -> Local<(String, String)> {
    let template = settings["ticketDetails"]["urlTemplate"]
        .as_str()
        .unwrap_or_default();
    if let Some(home) = file.browser.as_deref().filter(|v| v.starts_with("http://")) {
        let configured = settings["portalUrl"]
            .as_str()
            .unwrap_or_default()
            .trim_end_matches('/');
        let url = url::Url::parse(home).map_err(|_| STALE)?;
        if file.cached
            || file.test_mode
            || !template.is_empty()
            || home.trim_end_matches('/') != configured
            || !url.username().is_empty()
            || url.password().is_some()
            || url.host_str().is_none()
            || url.query().is_some()
            || url.fragment().is_some()
            || url.as_str() != home
        {
            return Err(STALE);
        }
        let base = format!("{configured}/front/ticket.form.php");
        return Ok((
            crate::hash(format!("{base}\n{id}")),
            format!("{base}?id={id}"),
        ));
    }
    let site = file.calendar_site(settings)?.ok_or(FILE_DETAIL)?;
    let pattern = calendar_tickets::ticket_pattern(&site, template).ok_or(STALE)?;
    Ok((
        team::ticket_key(&site, id.parse().map_err(|_| DIGITS)?)?,
        pattern.replace("{id}", id),
    ))
}
pub(super) fn identity_column(headers: &[String], settings: &Value) -> Local<usize> {
    let details = &settings["ticketDetails"];
    let configured = details["idColumn"].as_str().unwrap_or_default();
    let mut ids = headers.iter().enumerate().filter(|(_, name)| {
        if !configured.is_empty() {
            return name.as_str() == configured;
        }
        matches!(
            name.split_whitespace()
                .collect::<Vec<_>>()
                .join(" ")
                .to_ascii_lowercase()
                .as_str(),
            "id" | "identifiant" | "ticket id"
        )
    });
    let missing = if configured.is_empty() {
        "Aucune colonne ID, Identifiant ou Ticket ID n’a été trouvée. Configure explicitement la colonne d’identifiant des tickets."
    } else {
        "La colonne d’identifiant configurée est absente du tableau. Choisis son nom exact dans les réglages des tickets."
    };
    let (column, _) = ids.next().ok_or(missing)?;
    if ids.next().is_some() {
        return Err(
            "Plusieurs colonnes peuvent contenir l’identifiant du ticket. Configure une colonne au nom exact et unique.",
        );
    }
    Ok(column)
}
pub(super) fn resolve(file: &LocalFileState, settings: &Value, index: usize) -> Local<Value> {
    let column = identity_column(&file.table.headers, settings)?;
    let row = file.table.rows().get(index).ok_or(SELECT)?;
    let raw = row[column].trim();
    if raw.is_empty() || raw.encode_utf16().count() > 64 {
        return Err(
            "L’identifiant du ticket doit être un entier strictement positif, sans titre ni autre texte.",
        );
    }
    let id=glpi_pilot::ticket::normalize_id(raw).ok_or_else(||{
       let groups=raw.split([' ','\u{a0}','\u{202f}','\u{2007}']).filter(|g|!g.is_empty()).collect::<Vec<_>>();
       if groups.len()>1 && (groups[0].len()>3 || groups.iter().skip(1).any(|g|g.len()!=3)){
           "Les espaces dans l’identifiant doivent uniquement séparer des groupes de trois chiffres."
       }else{DIGITS}
    })?;
    let (key, url) = address(file, settings, &id)?;
    let title = file
        .mapping
        .indices(&file.table.headers)
        .get("title")
        .map_or_else(|| format!("Ticket {id}"), |&i| row[i].clone());
    let title = String::from_utf16_lossy(
        &title
            .encode_utf16()
            .take(2000)
            .map(|c| {
                if c <= 31 || (127..=159).contains(&c) {
                    32
                } else {
                    c
                }
            })
            .collect::<Vec<_>>(),
    );
    Ok(json!({"key":key,"id":id,"url":url,"title":title.trim()}))
}
pub(super) fn disposable(row: &Value, tabs: &[Value]) -> bool {
    row["pinned"] != true
        && row["offline"] != true
        && row["queueOrder"].is_null()
        && row["reminderAt"].is_null()
        && row["checklist"].as_array().is_some_and(Vec::is_empty)
        && ["notes", "followupDraft", "waitingFor"]
            .iter()
            .all(|k| row[*k] == "")
        && !tabs.contains(&row["key"])
}
pub(super) fn add(ctx: &Work<'_>, doc: &mut Value, a: &Value) -> Local<Value> {
    if a["revision"] != ctx.revision {
        return Err(STALE);
    }
    let file = ctx
        .file
        .ok_or("Chargez un relevé ou la démonstration pour ouvrir cet espace.")?;
    if file.cached {
        return Err(OFFLINE);
    }
    if file.browser.is_none() || file.test_mode {
        return Err(FILE_DETAIL);
    }
    let indices = a
        .get("rows")
        .ok_or("Champ requis : rows")?
        .as_array()
        .filter(|s| (1..=500).contains(&s.len()))
        .ok_or(SELECT)?;
    let size = file.table.rows().len();
    if indices
        .iter()
        .any(|i| i.as_u64().is_none_or(|v| v >= size as u64))
    {
        return Err(SELECT);
    }
    let mut seen = BTreeSet::new();
    let mut warnings = Vec::new();
    let (mut added, mut excluded) = (0, 0);
    let tabs = doc["openTicketKeys"].as_array().ok_or(BAD)?.clone();
    let entries = doc["tickets"].as_array_mut().ok_or(BAD)?;
    for item in indices {
        let i = item.as_u64().ok_or(SELECT)? as usize;
        if !seen.insert(i) {
            continue;
        }
        let row = match resolve(file, ctx.settings, i) {
            Ok(row) => row,
            Err(STALE) => return Err(STALE),
            Err(error) => {
                excluded += 1;
                if warnings.len() < 5 && !warnings.contains(&error) {
                    warnings.push(error)
                }
                continue;
            }
        };
        let idx = if let Some(i) = entries.iter().position(|v| v["key"] == row["key"]) {
            i
        } else {
            if entries.len() >= 500 {
                let (i, _) = entries
                    .iter()
                    .enumerate()
                    .filter(|(_, r)| disposable(r, &tabs))
                    .min_by_key(|(_, r)| instant(&r["lastOpenedAt"]))
                    .ok_or(FULL)?;
                entries.remove(i);
            }
            entries.push(ticket(&row));
            entries.len() - 1
        };
        entries[idx]["title"] = row["title"].clone();
        if entries[idx]["queueOrder"].is_null() {
            entries[idx]["queueOrder"] = json!(
                entries
                    .iter()
                    .filter(|r| !r["queueOrder"].is_null())
                    .count()
                    .min(499)
            );
            added += 1;
        }
    }
    Ok(json!({"revision":ctx.revision,"added":added,"excluded":excluded,"warnings":warnings}))
}
pub(super) fn move_row(doc: &mut Value, a: &Value) -> Local<()> {
    let id = index(doc, a)?;
    let direction = a
        .get("direction")
        .map_or(Some(1), Value::as_i64)
        .filter(|n| (-1..=1).contains(n))
        .ok_or("Valeur numérique hors limites : direction")?;
    let rows = doc["tickets"].as_array_mut().ok_or(BAD)?;
    let mut queue = rows
        .iter()
        .enumerate()
        .filter_map(|(i, r)| {
            r["queueOrder"]
                .as_u64()
                .map(|n| (n, r["key"].as_str().unwrap_or_default().to_owned(), i))
        })
        .collect::<Vec<_>>();
    queue.sort();
    if let Some(i) = queue.iter().position(|(_, _, j)| *j == id) {
        let next = (i as i64 + direction).clamp(0, queue.len() as i64 - 1);
        queue.swap(i, next as usize);
        for (pos, (_, _, j)) in queue.into_iter().enumerate() {
            rows[j]["queueOrder"] = json!(pos);
        }
    }
    Ok(())
}
