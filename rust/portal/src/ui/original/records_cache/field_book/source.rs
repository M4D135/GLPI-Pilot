//! The browser supplies keys only. Reconstruct the ticket description,
//! participants and state from the active observation under its own mapping.
use super::*;
const LOST: &str = "Le ticket est absent du relevé courant ou le relevé est archivé. Cela ne prouve pas sa suppression. Son contexte enregistré reste consultable, hors des totaux de départ vérifiés.";
const LOST_ORDINAL: &str = "Cette occurrence a été retirée de la série. Sa préparation reste conservée sans être comptée pour le départ.";
const LOST_TOUR: &str = "La tournée ou sa visite a été retirée. La fiche reste archivée, mais son matériel n’est plus totalisé pour le départ.";
const OFF: &str = "L’intervention a été supprimée du planning. Sa fiche est conservée, mais exclue des besoins à emporter.";
const NO_VISIT: &str =
    "Cette entrée est devenue une indisponibilité, pas une intervention à préparer.";
const CURRENT: &str = "Contexte rapproché des données actuellement connues sur ce poste ; ce contrôle n’est pas une collecte GLPI.";
const CHANGED: &str = "Dates, participants et état rapprochés du planning ou du relevé connu de ce poste. Le matériel enregistré est conservé ; aucune écriture GLPI.";
const SIZE: &str = "Les détails de la fiche dépassent 2 Mio. Réduisez les tickets liés ou les descriptions avant d’ouvrir cette préparation.";
pub(super) struct Observation {
    pub doc: Value,
    pub status: &'static str,
    pub message: &'static str,
    pub verified: bool,
}
#[derive(Default)]
pub(super) struct Source {
    pub revision: u64,
    pub tickets: BTreeMap<String, Value>,
    pub people: BTreeMap<String, String>,
    pub teams: Vec<Value>,
    pub resources: Vec<Value>,
    pub sites: Vec<Value>,
    pub personal: String,
    pub tours: Vec<Value>,
    pub series: BTreeSet<String>,
    pub visits: BTreeMap<String, Value>,
    pub selected: Option<BTreeSet<usize>>,
    pub historical: bool,
    details: BTreeMap<String, Value>,
}
fn short(raw: &str, n: usize) -> String {
    if raw.encode_utf16().count() <= n {
        return raw.to_owned();
    }
    let mut budget = n - 1;
    let mut out: String = raw
        .chars()
        .take_while(|c| {
            if let Some(left) = budget.checked_sub(c.len_utf16()) {
                budget = left;
                true
            } else {
                false
            }
        })
        .collect();
    out.push('…');
    out
}
fn digest(plan: &Value, tickets: &[Value], labels: &[&str], revision: u64) -> Local<String> {
    let bytes = team::wire(
        &json!({"plan":plan,"tickets":tickets,"participantLabels":labels,"sourceRevision":revision}),
        false,
    )?;
    let mut raw = String::from_utf8(bytes).map_err(|_| INVALID)?;
    // System.Text.Json writes typed timestamps with an unescaped offset.
    let mut rendered = BTreeSet::new();
    for (field, val) in [
        ("plannedStart", &plan["plannedStart"]),
        ("plannedEnd", &plan["plannedEnd"]),
    ]
    .into_iter()
    .chain(tickets.iter().map(|t| ("observedAt", &t["observedAt"])))
    {
        if let Some(time) = val.as_str()
            && rendered.insert((field, time))
        {
            chrono::DateTime::parse_from_rfc3339(time).map_err(|_| INVALID)?;
            let typed = format!("\"{field}\":\"{time}\"");
            raw = raw.replace(&typed.replace('+', "\\u002B"), &typed);
        }
    }
    Ok(crate::hash(raw).to_ascii_uppercase())
}
pub(super) fn restore(new: &mut Value, old: &Value) {
    for k in ["lines", "noMaterialsRequired", "preparationNote"] {
        new["plan"][k] = old["plan"][k].clone()
    }
    new["resolvedConflictKeys"] = old["resolvedConflictKeys"].clone();
}
impl Source {
    pub fn read(
        file: Option<&LocalFileState>,
        settings: &Value,
        revision: u64,
        store: &Store,
        role: Role,
        selected: Option<BTreeSet<usize>>,
    ) -> Local<Self> {
        let directory = store.calendar_directory(role, file)?;
        let mut this = Self {
            revision,
            selected,
            people: directory
                .keys()
                .map(|k| (k.clone(), directory.names.get(k).unwrap_or(k).clone()))
                .collect(),
            personal: s(&settings["dashboard"], "personalTechnician").to_string(),
            sites: list(&settings["cities"], "sites").to_vec(),
            ..Self::default()
        };
        let Some(file) = file else { return Ok(this) };
        this.historical = file.cached;
        this.teams = file.calendar_teams(settings)?;
        let cols = file.mapping.indices(&file.table.headers);
        for t in file.calendar_catalog(settings)? {
            let row = t["rowIndex"]
                .as_u64()
                .and_then(|i| file.table.rows().get(i as usize))
                .ok_or(INVALID)?;
            let cell = |k: &str, n| {
                short(
                    cols.get(k)
                        .and_then(|i| row.get(*i))
                        .map_or("", String::as_str),
                    n,
                )
            };
            let key = s(&t, "key").to_owned();
            let detail = json!({"key":key,"id":t["id"],"title":t["title"],"description":cell("description",200000),
                "status":short(s(&t,"status"),300),"type":short(s(&t,"type"),300),"requester":cell("requester",2000),"observedAt":file.loaded_at});
            this.details.insert(key.clone(), detail);
            if this.tickets.insert(key, t).is_some() {
                return Err(INVALID);
            }
        }
        Ok(this)
    }
    pub fn attach(&mut self, agenda: demo::diary::live::schedule::VisitIndex) {
        self.resources = agenda.resources;
        for r in &self.resources {
            let key = s(r, "key");
            let label = s(r, "label");
            if !key.is_empty() && !label.is_empty() {
                self.people.insert(key.into(), label.into());
            }
        }
        self.series = agenda.series;
        self.visits = agenda.events;
        self.tours = agenda.tours;
    }
    pub fn document(&self, kind: &str, key: &str) -> Local<Value> {
        let ticket = kind == "ticket";
        let record = if ticket {
            self.tickets
                .get(key)
                .filter(|_| !self.historical)
                .ok_or(LOST)?
        } else {
            if key.starts_with("tour:") {
                self.visits.get(key).ok_or(LOST_TOUR)?
            } else {
                let (id, ordinal) = key.rsplit_once(':').ok_or(OFF)?;
                if !self.series.contains(id) {
                    return Err(OFF);
                }
                ordinal
                    .parse::<u32>()
                    .map_err(|_| "Identité de visite invalide.")?;
                self.visits.get(key).ok_or(LOST_ORDINAL)?
            }
        };
        if !ticket && record["kind"] == "unavailability" {
            return Err(NO_VISIT);
        }
        let owner = json!({"kind":kind,"key":key,"occurrenceKey":""});
        let id = records::plan_id(&owner)?;
        let mut title = short(s(record, "title"), 300);
        if ticket && title.is_empty() {
            title = format!("Ticket {}", s(record, "id"))
        }
        let mut seen = BTreeSet::new();
        let participants = list(record, "participantKeys")
            .iter()
            .filter_map(Value::as_str)
            .filter(|k| seen.insert(*k))
            .collect::<Vec<_>>();
        let labels = participants
            .iter()
            .map(|k| short(self.people.get(*k).map_or(k, |s| s.as_str()), 400))
            .collect::<Vec<_>>();
        let contact = if ticket {
            self.sites
                .iter()
                .find(|v| v["id"] == record["siteId"])
                .map_or("", |v| s(v, "contact"))
        } else {
            s(record, "contact")
        };
        let state = if ticket {
            if record["active"] == true {
                "planned"
            } else {
                "done"
            }
        } else {
            match s(record, "state") {
                "done" => "done",
                "cancelled" => "cancelled",
                _ => "planned",
            }
        };
        let tour = s(record, "tourId");
        let plan = json!({"schemaVersion":1,"id":id,"owner":owner,"title":title,"siteId":s(record,"siteId"),
            "siteName":short(s(record,"location"),200),"address":short(s(record,"address"),1000),"contact":short(contact,1000),
            "plannedStart":record["startUtc"],"plannedEnd":record["endUtc"],"state":state,"participantKeys":participants,
            "tourIds":if tour.is_empty(){vec![]}else{vec![tour]},"noMaterialsRequired":false,"lines":[],"preparationNote":""});
        let tickets = if ticket {
            vec![self.details.get(key).ok_or(LOST)?.clone()]
        } else {
            list(record,"tickets").iter().map(|t|self.details.get(s(t,"key")).filter(|_|!self.historical).cloned().unwrap_or_else(||
                json!({"key":t["key"],"id":t["id"],"title":t["title"],"description":"","status":"","type":"","requester":"","observedAt":null})
            )).collect()
        };
        let stamp = digest(
            &plan,
            &tickets,
            &labels.iter().map(String::as_str).collect::<Vec<_>>(),
            record["revision"].as_u64().unwrap_or_default(),
        )?;
        let doc = json!({"schema":"glpi-pilot.field-preparation","format":1,"resolvedConflictKeys":[],
            "plan":plan,"tickets":tickets,"participantLabels":labels,"observedAtUtc":team::stamp(),"sourceStamp":stamp});
        records::validate_document(&doc)?;
        if team::wire(&doc, false)?.len() > 2 * 1024 * 1024 {
            return Err(SIZE);
        }
        Ok(doc)
    }
    pub fn observe(&self, row: &Sheet) -> Local<Observation> {
        let old = &row.payload;
        records::validate_document(old)?;
        let owner = &old["plan"]["owner"];
        let mut doc = match self.document(s(owner, "kind"), s(owner, "key")) {
            Ok(v) => v,
            Err(e @ (LOST | OFF | NO_VISIT | LOST_ORDINAL | LOST_TOUR)) => {
                return Ok(Observation {
                    doc: old.clone(),
                    status: if e == LOST { "unverified" } else { "missing" },
                    message: e,
                    verified: false,
                });
            }
            Err(e) => return Err(e),
        };
        restore(&mut doc, old);
        for t in doc["tickets"].as_array_mut().ok_or(INVALID)? {
            if t["description"] == ""
                && let Some(v) = list(old, "tickets")
                    .iter()
                    .find(|x| x["key"] == t["key"] && x["description"] != "")
            {
                t["description"] = v["description"].clone();
                t["observedAt"] = v["observedAt"].clone();
            }
        }
        let changed = doc["sourceStamp"] != old["sourceStamp"];
        Ok(Observation {
            doc,
            status: if changed { "updated" } else { "current" },
            message: if changed { CHANGED } else { CURRENT },
            verified: true,
        })
    }
}
