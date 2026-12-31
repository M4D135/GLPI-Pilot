//! Technician activity read from the current source, not a dispatch scenario.
//! Multi-owner tickets are counted once collectively, and once per owner.
use super::{ERR_BAD_FILE, Local, LocalFileState, Value, demo, json};
use crate::harvest::dispatch::{Book, original as prefs};
use chrono::{NaiveDate, NaiveDateTime};
use demo::tableaux::Source;
use glpi_pilot::{
    context::{plain, technician_display},
    permissions::Role,
};
use std::collections::{BTreeMap, BTreeSet};

mod coverage;
pub(in crate::ui::original) mod day;
pub(super) mod export;
pub(in crate::ui::original) mod overview;
pub(super) mod planning;
#[cfg(test)]
mod session;

const REV: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";
const NONE: &str = "Chargez un relevé ou la démonstration pour ouvrir cet espace.";
const KEY: &str = "Champ texte invalide : technicianKey";
const IDENTITY: &str = "Identité de technicien invalide.";
const DATE: &str = "Date attendue au format AAAA-MM-JJ.";
const NO_COLUMN: &str = "La colonne du technicien attribué est absente ou non reconnue. Ajoutez-la au relevé ou choisissez sa correspondance dans Réglages → Dashboard.";
const AMBIGUOUS: &str = "Plusieurs colonnes peuvent désigner le technicien attribué. Choisissez la correspondance dans Réglages → Dashboard.";
const KEYS: [&str; 8] = [
    "total", "active", "pending", "high", "overdue", "old", "stale", "soon",
];
const EXPLANATIONS: [&str; 8] = [
    "Toutes les lignes récupérées ; aucun filtre de l’aperçu appliqué.",
    "Nouveau, en cours attribué/planifié ou en attente. Les statuts inconnus sont exclus.",
    "Inclus dans les actifs reconnus. Comme dans GLPI, un ticket en attente n’est jamais compté en retard.",
    "Haute, très haute ou majeure, parmi les actifs dont la priorité est reconnue.",
    "Date d’échéance affichée antérieure à l’heure du calcul, hors tickets en attente, comme GLPI. Échéances absentes exclues. Indication calendaire, pas un verdict de conformité SLA.",
    "Âge calendaire des actifs dont la date d’ouverture est valide.",
    "Ancienneté de la dernière modification disponible ; cela ne prouve pas une absence de travail.",
    "Actifs avec échéance comprise entre maintenant et la fin de la fenêtre configurée.",
];
const ROLES: [usize; 8] = [0, 2, 2, 5, 21, 4, 3, 21];

impl LocalFileState {
    pub(in crate::ui::original) fn workload_source(&self, session: &Value) -> Local<Source<'_>> {
        let at = if self.cached {
            chrono::DateTime::parse_from_rfc3339(&self.loaded_at)
                .map_err(|_| ERR_BAD_FILE)?
                .naive_local()
        } else {
            demo::now()?
        };
        Ok(Source::local(&self.table, session, "", at, &self.mapping))
    }
    pub(in crate::ui::original) fn workload_date(&self) -> &str {
        &self.loaded_at
    }
}

pub(in crate::ui::original) struct Context<'a> {
    pub data: Option<&'a Source<'a>>,
    pub catalog: &'a [Value],
    pub extracted_at: &'a str,
    pub today: NaiveDate,
    pub identity: &'a str,
    pub historical: bool,
    pub revision: u64,
}

fn field<'a>(a: &'a Value, k: &str, n: usize, error: &'static str) -> Local<&'a str> {
    match &a[k] {
        Value::Null => Ok(""),
        v => v
            .as_str()
            .filter(|s| s.encode_utf16().count() <= n)
            .ok_or(error),
    }
}
fn page(a: &Value) -> Local<(usize, usize)> {
    let number =
        |k: &str, default: usize, min: usize, max: usize, error: &'static str| -> Local<usize> {
            let Some(v) = a.get(k) else {
                return Ok(default);
            };
            v.as_u64()
                .and_then(|n| usize::try_from(n).ok())
                .filter(|n| (min..=max).contains(n))
                .ok_or(error)
        };
    Ok((
        number(
            "page",
            0,
            0,
            100_000,
            "Valeur numérique hors limites : page",
        )?,
        number(
            "pageSize",
            50,
            1,
            100,
            "Valeur numérique hors limites : pageSize",
        )?,
    ))
}
fn key(text: &str) -> String {
    technician_display(text).to_uppercase()
}
fn clip(value: &str) -> String {
    let mut units = 0;
    for (i, c) in value.char_indices() {
        units += c.len_utf16();
        if units > 4000 {
            // The original serializer replaces a UTF-16 high surrogate left
            // by the preview cut with U+FFFD.
            let prefix = &value[..i];
            let end = if units == 4001 && c.len_utf16() == 2 {
                "�"
            } else {
                ""
            };
            return format!("{prefix}{end}… [texte tronqué dans cet aperçu]");
        }
    }
    value.to_owned()
}
fn days(now: NaiveDateTime, then: NaiveDateTime) -> f64 {
    (now - then).num_microseconds().unwrap_or_default() as f64 / 86_400_000_000.0
}
fn number(n: f64) -> Value {
    if n.fract() == 0.0 {
        json!(n as i64)
    } else {
        json!(n)
    }
}
pub(super) fn grouped(n: usize) -> String {
    let mut s = n.to_string();
    for pos in (1..s.len()).rev().skip(2).step_by(3) {
        s.insert(pos, '\u{202f}')
    }
    s
}

struct Observed {
    sample: [bool; 8],
    hit: [bool; 8],
    age: Option<f64>,
    idle: Option<f64>,
}
impl Observed {
    fn row(d: &Source<'_>, i: usize, soon: i64) -> Self {
        let status = crate::signals::status(d.cell(i, 2));
        let active = matches!(status, 1..=4);
        let mut sample = [false; 8];
        let mut hit = [false; 8];
        sample[0] = true;
        sample[1] = status != 0;
        sample[2] = sample[1];
        hit[0] = true;
        hit[1] = active;
        hit[2] = status == 4;
        let mut age = None;
        let mut idle = None;
        if active {
            sample[3] = d.eligible(i, "high");
            hit[3] = sample[3] && d.local_metric(i, "high").unwrap_or(false);
            if let Ok(due) = d.date(i, 21) {
                sample[4] = true;
                sample[7] = true;
                hit[4] = due < d.opened && status != 4;
                hit[7] = due >= d.opened && due - d.opened <= chrono::Duration::hours(soon);
            }
            let created = d.date(i, 4).ok().filter(|t| *t <= d.opened);
            if let Some(t) = created {
                sample[5] = true;
                age = Some(days(d.opened, t));
                hit[5] = (d.opened - t).num_days() >= d.days(true);
            }
            if let Ok(updated) = d.date(i, 3)
                && updated <= d.opened
                && created.is_none_or(|t| updated >= t)
            {
                sample[6] = true;
                idle = Some(days(d.opened, updated));
                hit[6] = (d.opened - updated).num_days() >= d.days(false);
            }
        }
        Self {
            sample,
            hit,
            age,
            idle,
        }
    }
}
#[derive(Default)]
struct Worker {
    name: String,
    identity: String,
    rows: [Vec<usize>; 8],
    samples: [usize; 8],
    multiple: usize,
    age: f64,
    idle: f64,
}
impl Worker {
    fn add(&mut self, i: usize, obs: &Observed, multiple: bool) {
        self.multiple += usize::from(multiple);
        self.age += obs.age.unwrap_or_default();
        self.idle += obs.idle.unwrap_or_default();
        for m in 0..KEYS.len() {
            self.samples[m] += usize::from(obs.sample[m]);
            if obs.hit[m] {
                self.rows[m].push(i)
            }
        }
    }
    fn population(&self, m: usize) -> usize {
        self.rows[usize::from(m >= 3)].len()
    }
    fn count(&self, d: &Source<'_>, m: usize) -> Option<usize> {
        let available = m == 0
            || (self.samples[1] > 0
                && d.mapped[ROLES[m]].is_some()
                && (m <= 2 || self.population(m) == 0 || self.samples[m] > 0));
        available.then_some(self.rows[m].len())
    }
    fn summary(
        &self,
        d: &Source<'_>,
        labels: &[String; 8],
        pref: &Value,
        date: NaiveDate,
    ) -> Local<Value> {
        let counts: [Option<usize>; 8] = std::array::from_fn(|m| self.count(d, m));
        let measures = KEYS
            .iter()
            .enumerate()
            .map(|(m, k)| {
                let sample = self.samples[m];
                let population = self.population(m);
                let coverage = if counts[m].is_some() {
                    format!(
                        "{} / {} lignes évaluables",
                        grouped(sample),
                        grouped(population)
                    )
                } else {
                    "Donnée indisponible dans ce périmètre".into()
                };
                json!({"key":k,"label":labels[m],"count":counts[m],"sample":sample,
                "population":population,"coverage":coverage,"explanation":EXPLANATIONS[m]})
            })
            .collect::<Vec<_>>();
        let capacity = prefs::capacities(pref, date)?[2];
        let load = counts[1]
            .zip(pref["activeTarget"].as_u64())
            .map(|(n, target)| number(100.0 * n as f64 / target as f64));
        let mean = |total: f64, m: usize| {
            (self.samples[m] > 0).then(|| number(total / self.samples[m] as f64))
        };
        Ok(json!({
            "key":self.identity,"name":self.name,"activeCount":counts[1],"pendingCount":counts[2],
            "highCount":counts[3],"overdueCount":counts[4],"oldCount":counts[5],"staleCount":counts[6],
            "unknownStatusCount":self.rows[0].len()-self.samples[1],"multipleAssignmentCount":self.multiple,
            "meanAgeDays":mean(self.age,5),"meanInactivityDays":mean(self.idle,6),"total":self.rows[0].len(),
            "favorite":pref["favorite"],"activeTarget":pref["activeTarget"],"loadPercent":load,
            "capacityMinutes":capacity,"unavailable":capacity==Some(0),"skills":pref["skills"],
            "primaryTerritories":pref["primaryTerritories"],"backupTerritories":pref["backupTerritories"],"measures":measures
        }))
    }
}

#[derive(Default)]
struct Activity {
    complete: bool,
    people: BTreeMap<String, Worker>,
    assigned: Vec<usize>,
    unassigned: Vec<usize>,
    multiple: Vec<usize>,
    message: String,
    soon: i64,
}

impl Activity {
    fn read(d: &Source<'_>) -> Self {
        let mut result = Self {
            complete: d.complete,
            soon: d.interpretation()["dueSoonHours"].as_i64().unwrap_or(24),
            ..Self::default()
        };
        let Some(col) = d.mapped[7] else {
            let ambiguous = d.mapping.is_some_and(|m| {
                m.bindings(&d.table.headers)
                    .iter()
                    .any(|b| b.key == "assignee" && b.state == "ambiguous")
            });
            result.message = if ambiguous { AMBIGUOUS } else { NO_COLUMN }.into();
            return result;
        };
        for (i, row) in d.table.rows().iter().enumerate() {
            let raw = row[col].trim();
            let names = match d.mapping {
                Some(m) => m.names("assignee", raw),
                None => crate::harvest::dispatch::labels(raw),
            };
            if names.is_empty() {
                result.unassigned.push(i);
                continue;
            }
            result.assigned.push(i);
            let obs = Observed::row(d, i, result.soon);
            let mut seen = BTreeSet::new();
            let owners = names
                .into_iter()
                .map(|name| (key(&name), name))
                .filter(|(k, _)| seen.insert(k.clone()))
                .collect::<Vec<_>>();
            let multiple = owners.len() > 1;
            if multiple {
                result.multiple.push(i)
            }
            for (identity, name) in owners {
                let person = result
                    .people
                    .entry(identity)
                    .or_insert_with_key(|k| Worker {
                        name,
                        identity: k.clone(),
                        ..Worker::default()
                    });
                person.add(i, &obs, multiple);
            }
        }
        result.message=if result.people.is_empty(){
            "Aucun technicien renseigné dans la colonne sélectionnée pour ce relevé."
        }else if !result.multiple.is_empty(){
            "Techniciens détectés dans le relevé. Les affectations multiples figurent dans chaque vue concernée ; leurs totaux ne s’additionnent pas."
        }else{
            "Techniciens détectés dans la colonne d’affectation du relevé. Le choix « Sélectionner » est mémorisé sur ce poste."
        }.into();
        if result
            .people
            .values()
            .any(|p| p.samples[1] < p.rows[0].len())
        {
            result.message.push_str(" Certains statuts sont absents ou non reconnus ; les volumes actifs connus peuvent être partiels.")
        }
        result
    }
    fn detail(&self, d: &Source<'_>, a: &Value, revision: u64) -> Local<Value> {
        let raw = field(a, "technicianKey", 400, KEY)?;
        let measure = if a["measure"].is_null() {
            "total"
        } else {
            field(a, "measure", 100, "Champ texte invalide : measure")?
        };
        let indices = if raw.is_empty() {
            match measure {
                "assigned" => &self.assigned,
                "unassigned" => &self.unassigned,
                "multiple" => &self.multiple,
                _ => return Err("Périmètre collectif inconnu."),
            }
        } else {
            let person = self
                .people
                .get(&key(raw))
                .ok_or("Technicien absent de ce relevé.")?;
            let m = KEYS
                .iter()
                .position(|&s| s == measure)
                .ok_or("Indicateur inconnu.")?;
            &person.rows[m]
        };
        let (page, size) = page(a)?;
        let rows = indices
            .iter()
            .skip(page * size)
            .take(size)
            .map(|&i| {
                let cells = d.table.rows()[i]
                    .iter()
                    .map(|s| clip(s))
                    .collect::<Vec<_>>();
                json!({"rowIndex":i,"values":cells})
            })
            .collect::<Vec<_>>();
        Ok(
            json!({"revision":revision,"total":indices.len(),"page":page,"pageSize":size,"headers":d.table.headers,"rows":rows}),
        )
    }
    fn overview(
        &self,
        d: &Source<'_>,
        context: &Context<'_>,
        a: &Value,
        book: &Book,
    ) -> Local<Value> {
        let search = plain(field(a, "search", 300, "Champ texte invalide : search")?);
        let (page, size) = page(a)?;
        let date = export::day(a, context.today)?;
        let mut filtered = Vec::new();
        for p in self.people.values() {
            if !search.is_empty() && !plain(&p.name).contains(&search) {
                continue;
            }
            let only = a
                .get("favorites")
                .map_or(Some(false), Value::as_bool)
                .ok_or("Choix invalide : favorites")?;
            let favorite = book.workload_favorite(&p.identity);
            if !only || favorite {
                filtered.push((favorite, p.count(d, 1), p))
            }
        }
        filtered.sort_by(|(fa, ca, a), (fb, cb, b)| {
            fb.cmp(fa)
                .then_with(|| cb.cmp(ca))
                .then_with(|| demo::vues::by_text(&a.name, &b.name))
        });
        let labels = [
            "Relevé".to_owned(),
            "Actifs".to_owned(),
            "En attente".to_owned(),
            "Priorités hautes actives".to_owned(),
            "Échéance dépassée".to_owned(),
            format!("Ouverts depuis ≥ {} j", d.days(true)),
            format!("Sans modification ≥ {} j", d.days(false)),
            format!("À échéance sous {} h", self.soon),
        ];
        let rows = filtered
            .iter()
            .skip(page * size)
            .take(size)
            .map(|(_, _, p)| p.summary(d, &labels, &book.workload_preference(&p.identity)?, date))
            .collect::<Local<Vec<_>>>()?;
        Ok(
            json!({"revision":context.revision,"available":d.mapped[7].is_some(),"message":self.message,
            "total":filtered.len(),"page":page,"pageSize":size,"sourceDate":context.extracted_at,
            "complete":d.complete,"personalTechnician":context.identity,"assigned":self.assigned.len(),
            "unassigned":self.unassigned.len(),"multiple":self.multiple.len(),"rows":rows}),
        )
    }
}

impl Context<'_> {
    pub(in crate::ui::original) fn request(
        &self,
        role: Role,
        op: &str,
        a: &Value,
        book: &mut Book,
    ) -> Local<Value> {
        demo::tableaux::check_access(role, op)?;
        match op {
            name if name.starts_with("workplace.planning.") => planning::request(self, book, op, a),
            "workplace.technicians.rows"
            | "workplace.technicians.get"
            | "workplace.technicians.coverage"
            | "workplace.technicians.relief" => {
                if a["revision"] != self.revision {
                    return Err(REV);
                }
                if op.ends_with(".coverage") || op.ends_with(".relief") {
                    return coverage::request(self, book, op, a);
                }
                let d = self.data.ok_or(NONE)?;
                let activity = Activity::read(d);
                if op.ends_with(".rows") {
                    activity.detail(d, a, self.revision)
                } else {
                    activity.overview(d, self, a, book)
                }
            }
            "workplace.technicians.preference" | "workplace.technicians.save" => {
                let identity = key(field(a, "technicianKey", 400, KEY)?);
                if identity.is_empty() || identity.chars().any(char::is_control) {
                    return Err(IDENTITY);
                }
                let pref = if op.ends_with(".save") {
                    let value = a.get("preference").ok_or("Champ requis : preference")?;
                    book.set_workload_preference(&identity, value)?
                } else {
                    book.workload_preference(&identity)?
                };
                Ok(json!({"key":identity,"preference":pref}))
            }
            _ => Err(NONE),
        }
    }
}
