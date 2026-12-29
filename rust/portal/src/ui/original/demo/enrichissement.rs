//! In-memory simulation wiring for workplace enrichment, day handover, outages and reminders.
//! Operates strictly on Demo's 60 seeded rows, simulated conversations/timelines, and personal state.
use super::{BAD, Demo, Local, team, time};
use chrono::{DateTime, Duration, NaiveDateTime, Utc};
use glpi_pilot::context::plain;
use glpi_pilot::ticket::treatment;
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "workplace.enrichment.get",
    "workplace.enrichment.open",
    "workplace.enrichment.prepare",
    "workplace.enrichment.update",
    "workplace.enrichment.run",
    "workplace.day.handover",
    "workplace.day.outages",
    "workplace.reminders.check",
];

const SIM_BASE_URL: &str = "https://simulation.glpi-pilot.invalid/front/ticket.form.php?id=";
const MAX_CANDIDATES: usize = 1000;
const MAX_READS: usize = 100;

const STALE_REV: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";
const BAD_ROWS: &str = "La sélection de lignes est invalide.";
const BAD_REFS_SCOPE: &str =
    "Les références appartiennent à une autre recherche ou à un contexte non vérifié.";
const TOO_MANY_REFS: &str = "La file accepte au maximum 1 000 références.";
const BAD_REF_ID: &str = "Une référence de la file n’a pas d’identifiant numérique positif.";
const BAD_REF_URL: &str = "Une référence de la file n’est pas une fiche ticket GLPI.";
const ABSENT_QUEUE: &str = "Référence absente de la file.";
const BAD_WAITING: &str = "Attente inconnue.";
const ABSENT_HANDOVER: &str = "Ticket absent de la relève.";
const NO_SERVICE_COL: &str = "Un service explicite et une date d’ouverture identifiables sont nécessaires. Aucun regroupement déduit des seuls titres.";

#[derive(Default)]
pub(super) struct State {
    queue: Queue,
    waiting: BTreeMap<usize, WaitingOverride>,
}

struct Queue {
    label: String,
    limit: usize,
    rows: Vec<usize>,
    results: BTreeMap<usize, Outcome>,
}

impl Default for Queue {
    fn default() -> Self {
        Self {
            label: String::new(),
            limit: 20,
            rows: Vec::new(),
            results: BTreeMap::new(),
        }
    }
}

#[derive(Clone)]
struct Outcome {
    id: String,
    url: String,
    state: &'static str,
    read_at: String,
    observed_status: String,
    sections: usize,
    message: &'static str,
}

#[derive(Clone)]
struct WaitingOverride {
    value: String,
    corrected_at: NaiveDateTime,
}

fn opt_text<'a>(a: &'a Value, key: &str, max_utf16: usize) -> Local<&'a str> {
    match a.get(key) {
        None | Some(Value::Null) => Ok(""),
        Some(Value::String(s)) if s.encode_utf16().count() <= max_utf16 && !s.contains('\0') => {
            Ok(s.trim())
        }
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
        _ => Err(STALE_REV),
    }
}

fn sim_url(id: &str) -> String {
    format!("{SIM_BASE_URL}{id}")
}

fn validate_ref(id: &str, url: &str) -> Local<()> {
    if id.is_empty() || id.len() > 20 || id == "0" || !id.bytes().all(|b| b.is_ascii_digit()) {
        return Err(BAD_REF_ID);
    }
    let Some(rest) = url
        .strip_prefix("https://")
        .or_else(|| url.strip_prefix("http://"))
    else {
        return Err(BAD_REF_URL);
    };
    if rest.contains('#') {
        return Err(BAD_REF_URL);
    }
    let path = rest.split_once('?').map_or(rest, |(before, _)| before);
    if !path.ends_with("/front/ticket.form.php") {
        return Err(BAD_REF_URL);
    }
    Ok(())
}

fn observed_status(fields: &[Vec<String>]) -> String {
    let mut vals = BTreeSet::new();
    for row in fields {
        if row.len() >= 2 {
            let h = plain(&row[0]);
            if matches!(h.as_str(), "statut" | "status" | "etat") && !row[1].trim().is_empty() {
                vals.insert(row[1].trim().to_owned());
            }
        }
    }
    match vals.len() {
        0 => "Non collecté".into(),
        1 => vals.into_iter().next().unwrap_or_default(),
        _ => "Champs contradictoires ; vérifier GLPI".into(),
    }
}

fn format_iso(dt: NaiveDateTime) -> String {
    dt.format("%Y-%m-%dT%H:%M:%S").to_string()
}

fn is_missing_value(raw: &str) -> bool {
    matches!(
        plain(raw).as_str(),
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

fn extract_symptoms(text: &str) -> BTreeSet<&'static str> {
    let mut clues = BTreeSet::new();
    for word in plain(text).split_whitespace() {
        let symptom = match word {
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
            _ => "",
        };
        if !symptom.is_empty() {
            clues.insert(symptom);
        }
    }
    clues
}

fn has_hhmm(raw: &str) -> bool {
    let bytes = raw.as_bytes();
    for i in 1..bytes.len().saturating_sub(2) {
        if bytes[i] == b':'
            && bytes[i - 1].is_ascii_digit()
            && bytes[i + 1].is_ascii_digit()
            && bytes[i + 2].is_ascii_digit()
        {
            return true;
        }
    }
    false
}

fn infer_waiting(
    timeline: &[Vec<String>],
    requester: &str,
    assignee: &str,
    updated_raw: &str,
    read_at: NaiveDateTime,
) -> (&'static str, Option<NaiveDateTime>, &'static str) {
    let mut events: Vec<(&Vec<String>, NaiveDateTime)> = Vec::new();
    for row in timeline {
        if row.len() < 4 {
            continue;
        }
        let Ok(dt) = time(&row[1]) else {
            return ("unknown", None, "Dernière action non établie");
        };
        events.push((row, dt));
    }
    if events.is_empty() {
        return ("unknown", None, "Dernière action non établie");
    }
    events.sort_by_key(|event| std::cmp::Reverse(event.1));
    if events.len() > 1 && events[0].1 == events[1].1 {
        return ("unknown", None, "Dernière action non établie");
    }
    let (latest, at) = events[0];
    if !treatment::contains(&latest[0], "suivi") && !treatment::contains(&latest[0], "followup") {
        return ("unknown", None, "Dernière action non établie");
    }
    if let Ok(modified) = time(updated_raw)
        && modified > read_at
    {
        return ("unknown", None, "Fiche modifiée depuis la dernière lecture");
    }
    let author = plain(&latest[2]);
    let req_norm = plain(requester);
    let asg_norm = plain(assignee);
    let matches_req = !author.is_empty() && !req_norm.is_empty() && author == req_norm;
    let matches_asg = !author.is_empty() && !asg_norm.is_empty() && author == asg_norm;

    let text = plain(&latest[3]);
    let action = if text.contains("attente du fournisseur")
        || text.contains("attente de la reponse du fournisseur")
        || text.contains("attente retour fournisseur")
    {
        "supplier"
    } else if text.contains("attente du demandeur")
        || text.contains("attente de votre reponse")
        || text.contains("attente retour demandeur")
    {
        "requester"
    } else if text.contains("a traiter en interne") || text.contains("attente de notre equipe") {
        "team"
    } else {
        "unknown"
    };

    if matches_req && !matches_asg {
        ("team", Some(at), "Auteur rapproché du relevé")
    } else if matches_asg && !matches_req {
        (action, Some(at), "Auteur rapproché du relevé")
    } else {
        ("unknown", Some(at), "Auteur non identifié")
    }
}

fn is_reminder_due(personal: &Value, now_utc: DateTime<Utc>) -> bool {
    let Some(rem_str) = personal["reminderAt"].as_str() else {
        return false;
    };
    let Ok(rem) = DateTime::parse_from_rfc3339(rem_str).map(|d| d.to_utc()) else {
        return false;
    };
    if rem > now_utc {
        return false;
    }
    if let Some(ack_str) = personal["reminderAcknowledgedAt"].as_str()
        && let Ok(ack) = DateTime::parse_from_rfc3339(ack_str).map(|d| d.to_utc())
        && ack >= rem
    {
        return false;
    }
    if let Some(snz_str) = personal["snoozedUntil"].as_str()
        && let Ok(snz) = DateTime::parse_from_rfc3339(snz_str).map(|d| d.to_utc())
        && snz > now_utc
    {
        return false;
    }
    true
}

impl Demo {
    pub(in crate::ui::original) fn enrichissement(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        match op {
            "workplace.enrichment.get" => Ok(self.enrichment_view(rev)),
            "workplace.enrichment.prepare" => self.enrichment_prepare(a, rev),
            "workplace.enrichment.open" => self.enrichment_open(a, rev),
            "workplace.enrichment.update" => self.update_queue(a, rev),
            "workplace.enrichment.run" => self.enrichment_run(rev),
            "workplace.day.handover" => self.day_handover(a, rev),
            "workplace.day.outages" => self.day_outages(a, rev),
            "workplace.reminders.check" => {
                Ok(self.reminders_check(DateTime::<Utc>::from(std::time::SystemTime::now())))
            }
            _ => Err(BAD),
        }
    }

    fn update_queue(&mut self, a: &Value, rev: u64) -> Local<Value> {
        if a.get("revision").is_some() {
            check_revision(a, rev)?
        }
        let current = &self.enrichissement.queue;
        let limit = opt_usize(a, "limit", current.limit, 1, MAX_READS)?;
        let label = if a.get("label").is_some() {
            opt_text(a, "label", 1000)?.to_owned()
        } else {
            current.label.clone()
        };
        let priority = opt_text(a, "priorityKey", 64)?;
        let remove = opt_text(a, "removeKey", 64)?;
        let reset = a
            .get("reset")
            .map_or(Some(false), Value::as_bool)
            .ok_or(BAD)?;
        if reset && a["confirmed"] != true {
            return Err("Confirmez la réinitialisation des résultats de la file.");
        }
        let mut rows = current.rows.clone();
        if !priority.is_empty() {
            rows.sort_by_key(|&i| self.key(i) != priority)
        }
        if !remove.is_empty() {
            rows.retain(|&i| self.key(i) != remove)
        }
        let q = &mut self.enrichissement.queue;
        q.label = label;
        q.limit = limit;
        q.results.retain(|i, _| !reset && rows.contains(i));
        q.rows = rows;
        Ok(self.enrichment_view(rev))
    }
    fn enrichment_view(&self, rev: u64) -> Value {
        let q = &self.enrichissement.queue;
        let rows: Vec<Value> = q
            .rows
            .iter()
            .enumerate()
            .filter_map(|(pos, &idx)| {
                let r = self.table.rows().get(idx)?;
                let id = &r[0];
                let url = sim_url(id);
                let outcome = q.results.get(&idx).map(|o| {
                    json!({
                        "ticket": { "id": o.id, "url": o.url },
                        "state": o.state,
                        "readAt": o.read_at,
                        "observedStatus": o.observed_status,
                        "sections": o.sections,
                        "message": o.message
                    })
                });
                Some(json!({
                    "order": pos + 1,
                    "ticketKey": self.key(idx),
                    "id": id,
                    "url": url,
                    "outcome": outcome
                }))
            })
            .collect();
        json!({
            "label": q.label,
            "limit": q.limit,
            "total": rows.len(),
            "revision": rev,
            "rows": rows
        })
    }

    fn enrichment_prepare(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_revision(a, rev)?;
        let raw_label = opt_text(a, "label", 1000)?;
        let label = if raw_label.is_empty() {
            "Lecture ciblée de tickets".to_owned()
        } else {
            raw_label.to_owned()
        };
        let limit = opt_usize(a, "limit", 20, 1, MAX_READS)?;
        let row_count = self.table.rows().len();
        let mut selected = Vec::new();
        let mut seen = BTreeSet::new();
        let mut warnings: Vec<&'static str> = Vec::new();
        let mut excluded = 0usize;

        if let Some(refs_val) = a.get("references") {
            let expected_scope = format!("simulation:{}", self.instance);
            let source_key = opt_text(a, "sourceKey", 128)?;
            if source_key.is_empty() || source_key != expected_scope {
                return Err(BAD_REFS_SCOPE);
            }
            let refs = refs_val.as_array().ok_or(BAD)?;
            if refs.len() > MAX_CANDIDATES {
                return Err(TOO_MANY_REFS);
            }
            for item in refs {
                let id = opt_text(item, "id", 20)?;
                let url = opt_text(item, "url", 2048)?;
                validate_ref(id, url)?;
                if let Some(idx) = self.table.rows().iter().position(|r| r[0] == id) {
                    if seen.insert(idx) {
                        selected.push(idx);
                    }
                } else {
                    excluded += 1;
                }
            }
        } else {
            let rows_val = a.get("rows").and_then(Value::as_array).ok_or(BAD_ROWS)?;
            if rows_val.len() > 1_000_000 {
                return Err(BAD_ROWS);
            }
            let mut indices = Vec::with_capacity(rows_val.len());
            for item in rows_val {
                let idx = usize::try_from(item.as_u64().ok_or(BAD_ROWS)?).map_err(|_| BAD_ROWS)?;
                if idx >= row_count {
                    return Err(BAD_ROWS);
                }
                indices.push(idx);
            }
            for idx in indices.iter().copied() {
                if seen.insert(idx) && selected.len() < MAX_CANDIDATES {
                    selected.push(idx);
                }
            }
            if indices.len() > MAX_CANDIDATES {
                warnings.push("Préparation limitée aux 1 000 premières lignes sélectionnées.");
            }
        }

        self.enrichissement.queue = Queue {
            label,
            limit,
            rows: selected,
            results: BTreeMap::new(),
        };
        Ok(json!({
            "queue": self.enrichment_view(rev),
            "excluded": excluded,
            "warnings": warnings
        }))
    }

    fn enrichment_open(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let key = opt_text(a, "ticketKey", 80)?;
        let idx = self
            .enrichissement
            .queue
            .rows
            .iter()
            .copied()
            .find(|&i| self.key(i) == key)
            .ok_or(ABSENT_QUEUE)?;
        if !self.reader.personal.contains_key(&idx) {
            self.ticket_op(
                "workplace.ticket.open",
                &json!({ "rowIndex": idx, "revision": rev }),
                rev,
            )?;
        }
        Ok(json!({ "ticketKey": self.key(idx) }))
    }

    fn enrichment_run(&mut self, rev: u64) -> Local<Value> {
        let limit = self.enrichissement.queue.limit;
        let planned: Vec<usize> = self
            .enrichissement
            .queue
            .rows
            .iter()
            .copied()
            .filter(|idx| {
                self.enrichissement
                    .queue
                    .results
                    .get(idx)
                    .is_none_or(|o| o.state != "Lu")
            })
            .take(limit)
            .collect();

        let mut attempted = 0usize;
        for idx in planned {
            let sections = self.sections(idx)?;
            let status = observed_status(&sections[0].rows);
            let id = self.table.rows()[idx][0].clone();
            let outcome = Outcome {
                url: sim_url(&id),
                id,
                state: "Lu",
                read_at: team::stamp(),
                observed_status: status,
                sections: sections.len(),
                message: "État observé lors de cette lecture ; aucune modification du relevé ou des archives.",
            };
            self.enrichissement.queue.results.insert(idx, outcome);
            attempted += 1;
        }
        Ok(json!({
            "queue": self.enrichment_view(rev),
            "interrupted": false,
            "attempted": attempted
        }))
    }

    fn handover_rows(&self) -> Vec<usize> {
        let identity = self.people.identity.as_str();
        self.table
            .rows()
            .iter()
            .enumerate()
            .filter(|(i, r)| {
                let active = !matches!(r[2].as_str(), "Résolu" | "Clos");
                let mine = !identity.is_empty() && r[7].to_uppercase() == identity;
                let saved = self.reader.personal.contains_key(i);
                active && (mine || saved)
            })
            .map(|(i, _)| i)
            .collect()
    }

    fn day_handover(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_revision(a, rev)?;
        let active_rows = self.handover_rows();

        if a.get("waitingFor").is_some() {
            let value = opt_text(a, "waitingFor", 20)?;
            if !matches!(value, "" | "unknown" | "team" | "requester" | "supplier") {
                return Err(BAD_WAITING);
            }
            let key = opt_text(a, "ticketKey", 2048)?;
            let idx = active_rows
                .into_iter()
                .find(|&i| self.key(i) == key)
                .ok_or(ABSENT_HANDOVER)?;
            if value.is_empty() {
                self.enrichissement.waiting.remove(&idx);
            } else {
                self.enrichissement.waiting.insert(
                    idx,
                    WaitingOverride {
                        value: value.to_owned(),
                        corrected_at: self.opened,
                    },
                );
            }
            return Ok(json!({ "saved": true }));
        }

        let hours = opt_usize(a, "hours", 12, 1, 72)?;
        let now_local = self.opened;
        let end_local = now_local + Duration::hours(hours as i64);
        let now_utc = DateTime::<Utc>::from(std::time::SystemTime::now());

        let mut entries: Vec<(bool, Option<NaiveDateTime>, Value)> = Vec::new();
        for idx in active_rows {
            let r = &self.table.rows()[idx];
            let sections = self.sections(idx)?;
            let (inferred, inferred_at, basis) =
                infer_waiting(&sections[1].rows, &r[6], &r[7], &r[3], self.opened);

            let due = time(&r[21]).ok().filter(|&d| d <= end_local);
            let waiting = r[2] == "En attente";

            let no_next = match self.reader.personal.get(&idx) {
                Some(p) => {
                    let has_open_task = p["checklist"]
                        .as_array()
                        .is_some_and(|list| list.iter().any(|item| item["done"] != true));
                    let future_reminder = p["reminderAt"]
                        .as_str()
                        .and_then(|s| DateTime::parse_from_rfc3339(s).ok())
                        .is_some_and(|d| d.to_utc() >= now_utc);
                    let future_snooze = p["snoozedUntil"]
                        .as_str()
                        .and_then(|s| DateTime::parse_from_rfc3339(s).ok())
                        .is_some_and(|d| d.to_utc() > now_utc);
                    !has_open_task && !future_reminder && !future_snooze
                }
                None => true,
            };

            let waiting_for = match self.enrichissement.waiting.get(&idx) {
                Some(ov) if inferred_at.is_none_or(|at| at <= ov.corrected_at) => ov.value.as_str(),
                _ => "",
            };
            let effective = if waiting_for.is_empty() {
                inferred
            } else {
                waiting_for
            };

            entries.push((
                effective == "team",
                due,
                json!({
                    "ticketKey": self.key(idx),
                    "id": r[0],
                    "title": r[1],
                    "due": due.map(format_iso),
                    "waiting": waiting,
                    "noNext": no_next,
                    "inferred": inferred,
                    "at": inferred_at.map(format_iso),
                    "basis": basis,
                    "waitingFor": waiting_for
                }),
            ));
        }

        entries.sort_by(|a, b| {
            b.0.cmp(&a.0).then_with(|| match (a.1, b.1) {
                (Some(da), Some(db)) => da.cmp(&db),
                (Some(_), None) => std::cmp::Ordering::Less,
                (None, Some(_)) => std::cmp::Ordering::Greater,
                (None, None) => std::cmp::Ordering::Equal,
            })
        });

        let items: Vec<Value> = entries.into_iter().map(|(_, _, v)| v).collect();
        Ok(json!({
            "items": items,
            "end": format_iso(end_local),
            "now": format_iso(now_local),
            "extractedAt": format_iso(self.opened)
        }))
    }

    fn day_outages(&self, a: &Value, rev: u64) -> Local<Value> {
        check_revision(a, rev)?;
        let unique_col = |labels: &[&str]| -> Option<usize> {
            let matches: Vec<usize> = self
                .table
                .headers
                .iter()
                .enumerate()
                .filter(|(_, h)| labels.contains(&plain(h).as_str()))
                .map(|(i, _)| i)
                .collect();
            (matches.len() == 1).then(|| matches[0])
        };

        let service_col = unique_col(&[
            "service",
            "service concerne",
            "service impacte",
            "service affecte",
            "affected service",
            "business service",
        ]);
        let Some(service_col) = service_col else {
            return Ok(json!({ "message": NO_SERVICE_COL }));
        };
        let site_col = unique_col(&["site", "site concerne"]).unwrap_or(19);
        let day = self.opened.date();

        #[derive(Clone)]
        struct Entry {
            row_index: usize,
            id: String,
            title: String,
            at: NaiveDateTime,
            timed: bool,
            service: String,
            site: String,
            symptoms: BTreeSet<&'static str>,
        }

        let mut clusters: BTreeMap<(String, String, bool), Vec<Entry>> = BTreeMap::new();
        for (i, r) in self.table.rows().iter().enumerate() {
            if matches!(r[2].as_str(), "Résolu" | "Clos") {
                continue;
            }
            let service = r.get(service_col).map_or("", |s| s.trim());
            if is_missing_value(service) {
                continue;
            }
            let Ok(at) = time(&r[4]) else {
                continue;
            };
            if at.date() != day {
                continue;
            }
            let raw_site = r.get(site_col).map_or("", |s| s.trim());
            let site = if is_missing_value(raw_site) {
                String::new()
            } else {
                raw_site.to_owned()
            };
            let timed = has_hhmm(&r[4]);
            let combined = format!("{} {}", r[1], r[18].chars().take(2000).collect::<String>());
            let key = (plain(service), plain(&site), timed);
            clusters.entry(key).or_default().push(Entry {
                row_index: i,
                id: r[0].clone(),
                title: r[1].clone(),
                at,
                timed,
                service: service.to_owned(),
                site,
                symptoms: extract_symptoms(&combined),
            });
        }

        const STOPWORDS: &[&str] = &[
            "avec", "dans", "pour", "plus", "depuis", "probleme", "demande", "ticket",
        ];

        let mut groups = Vec::new();
        for (_, mut list) in clusters {
            list.sort_by_key(|e| e.at);
            let mut start = 0;
            while start + 2 < list.len() {
                let first = &list[start];
                let mut end = start + 1;
                while end < list.len()
                    && (!first.timed || list[end].at - first.at <= Duration::minutes(60))
                {
                    end += 1;
                }
                if end - start < 3 {
                    start += 1;
                    continue;
                }
                let slice = &list[start..end];
                let mut term_counts: BTreeMap<String, usize> = BTreeMap::new();
                let mut sym_ids: BTreeMap<&'static str, Vec<String>> = BTreeMap::new();
                for item in slice {
                    let words: BTreeSet<String> = plain(&item.title)
                        .split_whitespace()
                        .filter(|w| w.chars().count() >= 4 && !STOPWORDS.contains(w))
                        .map(str::to_owned)
                        .collect();
                    for w in words {
                        *term_counts.entry(w).or_default() += 1;
                    }
                    for &sym in &item.symptoms {
                        sym_ids.entry(sym).or_default().push(item.id.clone());
                    }
                }
                let mut terms_vec: Vec<(String, usize)> =
                    term_counts.into_iter().filter(|(_, c)| *c >= 3).collect();
                terms_vec.sort_by(|a, b| b.1.cmp(&a.1).then_with(|| a.0.cmp(&b.0)));
                let terms: Vec<String> = terms_vec.into_iter().take(6).map(|(w, _)| w).collect();

                let mut sym_vec: Vec<(&'static str, Vec<String>)> = sym_ids
                    .into_iter()
                    .filter(|(_, ids)| ids.len() >= 3)
                    .collect();
                sym_vec.sort_by(|a, b| b.1.len().cmp(&a.1.len()).then_with(|| a.0.cmp(b.0)));
                let symptoms: Vec<Value> = sym_vec
                    .into_iter()
                    .map(|(label, ids)| json!({ "label": label, "ids": ids }))
                    .collect();

                let range = if first.timed {
                    format!(
                        "{} – {}",
                        first.at.format("%H:%M"),
                        slice[slice.len() - 1].at.format("%H:%M")
                    )
                } else {
                    "Heure non renseignée, journée entière".to_owned()
                };
                let tickets: Vec<Value> = slice
                    .iter()
                    .map(|x| {
                        json!({
                            "id": x.id,
                            "title": x.title.chars().take(220).collect::<String>(),
                            "rowIndex": x.row_index,
                            "time": if x.timed { x.at.format("%H:%M").to_string() } else { String::new() }
                        })
                    })
                    .collect();
                groups.push(json!({
                    "service": first.service,
                    "site": first.site,
                    "timed": first.timed,
                    "terms": terms,
                    "symptoms": symptoms,
                    "range": range,
                    "tickets": tickets
                }));
                start = end;
            }
        }

        Ok(json!({
            "groups": groups,
            "revision": rev,
            "day": day.format("%d/%m/%Y").to_string(),
            "complete": true
        }))
    }

    fn reminders_check(&self, now_utc: DateTime<Utc>) -> Value {
        let count = self
            .reader
            .personal
            .values()
            .filter(|p| is_reminder_due(p, now_utc))
            .count();
        // Desktop notifications are never emitted from simulation mode.
        json!({
            "count": count,
            "notified": false,
            "deferred": true
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn demo() -> Demo {
        Demo::at(Value::Null, time("01/03/2024 08:00").unwrap()).unwrap()
    }

    #[test]
    fn enrichment_prepare_run_and_open_follow_real_rows_and_reject_stale_or_invalid() {
        let mut d = demo();
        let empty = d
            .enrichissement("workplace.enrichment.get", &json!({}), 5)
            .unwrap();
        assert_eq!(empty["total"], 0);
        assert_eq!(empty["limit"], 20);

        assert_eq!(
            d.enrichissement(
                "workplace.enrichment.prepare",
                &json!({ "revision": 4, "rows": [0, 1] }),
                5
            )
            .unwrap_err(),
            STALE_REV
        );
        assert_eq!(
            d.enrichissement(
                "workplace.enrichment.prepare",
                &json!({ "revision": 5, "rows": [60] }),
                5
            )
            .unwrap_err(),
            BAD_ROWS
        );

        let prepared = d
            .enrichissement(
                "workplace.enrichment.prepare",
                &json!({ "revision": 5, "rows": [0, 3, 0], "limit": 1, "label": "Lot test" }),
                5,
            )
            .unwrap();
        assert_eq!(prepared["queue"]["total"], 2);
        assert_eq!(prepared["queue"]["label"], "Lot test");
        assert_eq!(prepared["queue"]["limit"], 1);

        // First run respects limit = 1 and reads real status from row 0.
        let run1 = d
            .enrichissement("workplace.enrichment.run", &json!({}), 5)
            .unwrap();
        assert_eq!(run1["attempted"], 1);
        assert_eq!(run1["interrupted"], false);
        assert_eq!(run1["queue"]["rows"][0]["outcome"]["state"], "Lu");
        assert_eq!(
            run1["queue"]["rows"][0]["outcome"]["observedStatus"],
            d.table.rows()[0][2]
        );
        assert_eq!(run1["queue"]["rows"][0]["outcome"]["sections"], 2);
        assert!(run1["queue"]["rows"][1]["outcome"].is_null());

        // Second run resumes remaining unread row 3.
        let run2 = d
            .enrichissement("workplace.enrichment.run", &json!({}), 5)
            .unwrap();
        assert_eq!(run2["attempted"], 1);
        assert_eq!(run2["queue"]["rows"][1]["outcome"]["state"], "Lu");

        // Third run skips already read rows.
        let run3 = d
            .enrichissement("workplace.enrichment.run", &json!({}), 5)
            .unwrap();
        assert_eq!(run3["attempted"], 0);

        // Open by ticketKey works for queued ticket and rejects unknown key.
        let key3 = d.key(3);
        let opened = d
            .enrichissement(
                "workplace.enrichment.open",
                &json!({ "ticketKey": key3 }),
                5,
            )
            .unwrap();
        assert_eq!(opened["ticketKey"], key3);
        assert_eq!(
            d.enrichissement(
                "workplace.enrichment.open",
                &json!({ "ticketKey": "absent-key" }),
                5
            )
            .unwrap_err(),
            ABSENT_QUEUE
        );
    }

    #[test]
    fn handover_uses_active_tickets_and_supports_local_waiting_override() {
        let mut d = demo();
        // Open an active ticket (row 0 is "En cours (attribué)" since (0+1)%6 == 1).
        let open = d
            .ticket_op(
                "workplace.ticket.open",
                &json!({ "rowIndex": 0, "revision": 7 }),
                7,
            )
            .unwrap();
        let key0 = open["personal"]["key"].as_str().unwrap().to_owned();

        assert_eq!(
            d.enrichissement("workplace.day.handover", &json!({ "revision": 6 }), 7)
                .unwrap_err(),
            STALE_REV
        );

        let before = d
            .enrichissement(
                "workplace.day.handover",
                &json!({ "revision": 7, "hours": 24 }),
                7,
            )
            .unwrap();
        let items = before["items"].as_array().unwrap();
        assert_eq!(items.len(), 1);
        assert_eq!(items[0]["ticketKey"], key0);
        assert_eq!(items[0]["waitingFor"], "");

        // Reject invalid waitingFor value.
        assert_eq!(
            d.enrichissement(
                "workplace.day.handover",
                &json!({ "revision": 7, "ticketKey": key0, "waitingFor": "autre" }),
                7
            )
            .unwrap_err(),
            BAD_WAITING
        );

        // Save local waitingFor override and verify it persists.
        let saved = d
            .enrichissement(
                "workplace.day.handover",
                &json!({ "revision": 7, "ticketKey": key0, "waitingFor": "supplier" }),
                7,
            )
            .unwrap();
        assert_eq!(saved["saved"], true);
        let after = d
            .enrichissement(
                "workplace.day.handover",
                &json!({ "revision": 7, "hours": 24 }),
                7,
            )
            .unwrap();
        assert_eq!(after["items"][0]["waitingFor"], "supplier");
    }

    #[test]
    fn outages_refuses_guessing_without_explicit_service_column() {
        let mut d = demo();
        assert_eq!(
            d.enrichissement("workplace.day.outages", &json!({ "revision": 2 }), 3)
                .unwrap_err(),
            STALE_REV
        );
        let res = d
            .enrichissement("workplace.day.outages", &json!({ "revision": 3 }), 3)
            .unwrap();
        assert_eq!(res["message"], NO_SERVICE_COL);
    }

    #[test]
    fn reminders_check_counts_due_unacknowledged_and_never_notifies_in_simulation() {
        let mut d = demo();
        let k0 = d
            .ticket_op(
                "workplace.ticket.open",
                &json!({ "rowIndex": 0, "revision": 1 }),
                1,
            )
            .unwrap()["personal"]["key"]
            .as_str()
            .unwrap()
            .to_owned();
        let k1 = d
            .ticket_op(
                "workplace.ticket.open",
                &json!({ "rowIndex": 1, "revision": 1 }),
                1,
            )
            .unwrap()["personal"]["key"]
            .as_str()
            .unwrap()
            .to_owned();

        // Past reminder on row 0 (due), snoozed past reminder on row 1 (not due).
        d.ticket_op(
            "workplace.personal.save",
            &json!({ "ticketKey": k0, "reminderAt": "2020-01-01T08:00:00Z" }),
            1,
        )
        .unwrap();
        d.ticket_op(
            "workplace.personal.save",
            &json!({
                "ticketKey": k1,
                "reminderAt": "2020-01-01T08:00:00Z",
                "snoozedUntil": "2099-01-01T08:00:00Z"
            }),
            1,
        )
        .unwrap();

        let check = d
            .enrichissement("workplace.reminders.check", &json!({}), 1)
            .unwrap();
        assert_eq!(check["count"], 1);
        assert_eq!(check["notified"], false);
        assert_eq!(check["deferred"], true);

        // Acknowledge row 0 -> count drops to 0.
        d.ticket_op(
            "workplace.personal.save",
            &json!({ "ticketKey": k0, "acknowledge": true }),
            1,
        )
        .unwrap();
        let check2 = d
            .enrichissement("workplace.reminders.check", &json!({}), 1)
            .unwrap();
        assert_eq!(check2["count"], 0);
    }
}
