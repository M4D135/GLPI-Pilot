//! Outage clues require a service and the observation's opening day.
//! Descriptions only contribute allow-listed symptoms. They are never emitted.
use super::*;
use std::cmp::Reverse;
use std::sync::LazyLock;

const NEED: &str = "Un service explicite et une date d’ouverture identifiables sont nécessaires. Aucun regroupement déduit des seuls titres.";
static TIMED: LazyLock<regex::Regex> =
    LazyLock::new(|| regex::Regex::new(r"\d{1,2}:\d{2}").unwrap());

fn missing(s: &str) -> bool {
    matches!(
        mapping::norm(s).as_str(),
        "" | "0"
            | "aucun"
            | "aucune"
            | "none"
            | "null"
            | "inconnu"
            | "non renseigne"
            | "n a"
            | "n d"
    )
}

fn symptom(word: &str) -> Option<&'static str> {
    Some(match word {
        "lent" | "lente" | "lenteurs" | "lenteur" | "ralenti" | "ralentissement"
        | "ralentissements" | "rame" => "Lenteurs",
        "inaccessible" | "indisponible" | "panne" | "coupe" | "coupure" | "coupures"
        | "injoignable" | "indisponibilite" => "Indisponibilité",
        "deconnexion" | "deconnecte" | "deconnexions" | "instable" | "intermittent" => {
            "Déconnexions"
        }
        "authentification" | "login" | "identification" | "identifiants" | "password" => {
            "Authentification"
        }
        "impression" | "imprime" | "imprimer" => "Impression",
        "plantage" | "plante" | "crash" | "fige" | "freeze" => "Blocage de l’application",
        "403" => "Erreur 403",
        "404" => "Erreur 404",
        "500" => "Erreur 500",
        "502" => "Erreur 502",
        "503" => "Erreur 503",
        "504" => "Erreur 504",
        _ => return None,
    })
}

fn preview(text: &str, limit: usize) -> String {
    let mut chars = text.encode_utf16();
    let mut result = String::from_utf16_lossy(&chars.by_ref().take(limit).collect::<Vec<_>>());
    if chars.next().is_some() {
        result.push_str("… [texte tronqué dans cet aperçu]")
    }
    result
}

fn title(text: &str) -> String {
    let cleaned = text
        .chars()
        .map(|c| if c.is_control() { ' ' } else { c })
        .collect::<String>();
    String::from_utf16_lossy(&cleaned.encode_utf16().take(2000).collect::<Vec<_>>())
        .trim()
        .to_owned()
}

struct Entry<'a> {
    row: usize,
    id: &'a str,
    at: NaiveDateTime,
    timed: bool,
    service: &'a str,
    site: &'a str,
    title: String,
    symptoms: Vec<&'static str>,
}

fn group(entries: &[Entry<'_>]) -> Value {
    let mut terms = BTreeMap::new();
    let mut symptoms = BTreeMap::new();
    let mut tickets = Vec::new();
    for e in entries {
        let text = mapping::norm(&e.title);
        let mut seen = BTreeSet::new();
        for word in text.split_whitespace() {
            if word.encode_utf16().count() < 4
                || matches!(
                    word,
                    "avec"
                        | "dans"
                        | "pour"
                        | "plus"
                        | "depuis"
                        | "probleme"
                        | "demande"
                        | "ticket"
                )
                || !seen.insert(word)
            {
                continue;
            }
            let ordinal = terms.len();
            terms.entry(word.to_owned()).or_insert((0usize, ordinal)).0 += 1;
        }
        for &label in &e.symptoms {
            let ordinal = symptoms.len();
            symptoms
                .entry(label)
                .or_insert((Vec::new(), ordinal))
                .0
                .push(e.id);
        }
        tickets.push(
            json!({"id":e.id,"title":preview(&e.title,220),"rowIndex":e.row,
            "time":if e.timed{e.at.format("%H:%M").to_string()}else{String::new()}}),
        );
    }
    // LINQ group ties preserve first appearance, including the order of the
    // symptoms in the title and description of a single ticket.
    let mut terms = terms
        .into_iter()
        .filter(|(_, (n, _))| *n >= 3)
        .collect::<Vec<_>>();
    terms.sort_unstable_by_key(|(_, (n, ordinal))| (Reverse(*n), *ordinal));
    let terms = terms
        .into_iter()
        .take(6)
        .map(|(word, _)| word)
        .collect::<Vec<_>>();
    let mut symptoms = symptoms
        .into_iter()
        .filter(|(_, (ids, _))| ids.len() >= 3)
        .collect::<Vec<_>>();
    symptoms.sort_unstable_by_key(|(_, (ids, ordinal))| (Reverse(ids.len()), *ordinal));
    let symptoms = symptoms
        .into_iter()
        .map(|(label, (ids, _))| json!({"label":label,"ids":ids}))
        .collect::<Vec<_>>();
    let first = &entries[0];
    let range = if first.timed {
        format!(
            "{} – {}",
            first.at.format("%H:%M"),
            entries[entries.len() - 1].at.format("%H:%M")
        )
    } else {
        "Heure non renseignée, journée entière".to_owned()
    };
    json!({"service":first.service,"site":first.site,"timed":first.timed,"terms":terms,
        "symptoms":symptoms,"range":range,"tickets":tickets})
}

fn windows(mut events: Vec<Entry<'_>>, groups: &mut Vec<Value>) {
    events.sort_by_key(|e| e.at);
    let mut start = 0;
    while start + 2 < events.len() {
        let first = &events[start];
        let mut end = start + 1;
        while end < events.len()
            && (!first.timed || events[end].at - first.at <= chrono::Duration::minutes(60))
        {
            end += 1;
        }
        if end - start < 3 {
            start += 1;
            continue;
        }
        groups.push(group(&events[start..end]));
        start = end;
    }
}

pub(super) fn read(
    file: &LocalFileState,
    session: &Value,
    settings: &Value,
    revision: u64,
) -> Local<Value> {
    let headers = &file.table.headers;
    let unique = |labels: &[&str]| {
        let mut positions = headers
            .iter()
            .enumerate()
            .filter(|(_, header)| labels.contains(&mapping::norm(header).as_str()));
        let index = positions.next()?.0;
        positions.next().is_none().then_some(index)
    };
    let extracted = DateTime::parse_from_rfc3339(&file.loaded_at).map_err(|_| ERR_BAD_FILE)?;
    let day = extracted.date_naive();
    let data = Source::local(
        &file.table,
        session,
        "",
        extracted.naive_local(),
        &file.mapping,
    );
    let service = unique(&[
        "service",
        "service concerne",
        "service impacte",
        "service affecte",
        "affected service",
        "business service",
    ]);
    let (Some(service), Some(created)) = (service, data.mapped[4]) else {
        return Ok(json!({"message":NEED}));
    };
    let site = unique(&["site", "site concerne"]).or(data.mapped[19]);
    let description = file.mapping.indices(headers).get("description").copied();
    let catalog = file.dispatch_catalog(settings)?;
    let ctx = Context {
        data: Some(&data),
        catalog: &catalog,
        extracted_at: &file.loaded_at,
        today: day,
        identity: "",
        historical: file.cached || session["historical"] == true,
        revision,
    };
    let mut indices = BTreeMap::new();
    let mut clusters = Vec::new();
    for ticket in coverage::dispatch(&ctx) {
        let row = &file.table.rows()[ticket.row];
        let service = row[service].trim();
        if missing(service) {
            continue;
        }
        let raw = row[created].trim();
        let Some(at) = file
            .mapping
            .date_at(raw, *extracted.offset())
            .filter(|date| date.date() == day)
        else {
            continue;
        };
        let site = site.map_or("", |i| row[i].trim());
        let site = if missing(site) { "" } else { site };
        let timed = TIMED.is_match(raw);
        let title = title(data.cell(ticket.row, 1));
        let body = description.map_or("", |i| row[i].trim());
        let clue = mapping::norm(&format!("{} {}", title, preview(body, 2000)));
        let mut seen = BTreeSet::new();
        let symptoms = clue
            .split_whitespace()
            .filter_map(symptom)
            .filter(|s| seen.insert(*s))
            .collect();
        let key = (mapping::norm(service), mapping::norm(site), timed);
        let idx = *indices.entry(key).or_insert_with(|| {
            let slot = clusters.len();
            clusters.push(Vec::new());
            slot
        });
        clusters[idx].push(Entry {
            row: ticket.row,
            id: ticket.id,
            at,
            timed,
            service,
            site,
            title,
            symptoms,
        });
    }
    let mut groups = Vec::new();
    for events in clusters {
        windows(events, &mut groups)
    }
    Ok(
        json!({"groups":groups,"revision":revision,"day":day.format("%d/%m/%Y").to_string(),"complete":data.complete}),
    )
}
