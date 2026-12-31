//! 6.4 dispatch estimates. A recommendation ignores the proposal for the
//! ticket being reconsidered. The overview includes every present proposal.
use super::*;
use demo::vues::by_text;

const MODEL: &str = "Somme des modèles déclarés par catégorie ; durée générale pour les autres actifs. Fourchette inconnue si un actif ou une proposition n’a pas de bornes déclarées. La proposition remplace les affectations du ticket.";
const GENERIC: &str = "Estimation générale déclarée ; fourchette non renseignée";

#[derive(Clone, Copy, Default)]
struct DurationRange {
    middle: Option<i64>,
    minimum: Option<i64>,
    maximum: Option<i64>,
}

impl DurationRange {
    fn add(&mut self, other: Self, sign: i64) {
        // Missing bounds stay unknown, even when removing the original owner.
        let combine = |x: Option<i64>, y: Option<i64>| x.zip(y).map(|(x, y)| x + sign * y);
        self.middle = combine(self.middle, other.middle);
        self.minimum = combine(self.minimum, other.minimum);
        self.maximum = combine(self.maximum, other.maximum);
    }
    fn nonnegative(self) -> Self {
        let clamp = |v: Option<i64>| v.map(|n| n.max(0));
        Self {
            middle: clamp(self.middle),
            minimum: clamp(self.minimum),
            maximum: clamp(self.maximum),
        }
    }
}

struct Models<'a> {
    general: Option<i64>,
    specific: BTreeMap<String, &'a Value>,
}
impl<'a> Models<'a> {
    fn read(pref: &'a Value) -> Self {
        let specific = pref["categoryEstimates"]
            .as_array()
            .into_iter()
            .flatten()
            .filter_map(|m| Some((m["category"].as_str()?.trim().to_uppercase(), m)))
            .collect();
        Self {
            general: pref["estimatedTicketMinutes"].as_i64(),
            specific,
        }
    }
    fn estimate(&self, category: &str) -> (DurationRange, Option<&str>) {
        if let Some(model) = self.specific.get(&category.trim().to_uppercase()) {
            (
                DurationRange {
                    middle: model["minutes"].as_i64(),
                    minimum: model["minimumMinutes"].as_i64(),
                    maximum: model["maximumMinutes"].as_i64(),
                },
                model["category"].as_str(),
            )
        } else {
            (
                DurationRange {
                    middle: self.general,
                    ..DurationRange::default()
                },
                None,
            )
        }
    }
}

#[derive(Default)]
struct Jobs<'a> {
    // A duplicated or unidentifiable row still counts once for this worker,
    // with the general model rather than a guessed ticket category.
    observed: BTreeMap<usize, Option<&'a str>>,
    removed: Vec<&'a str>,
    proposals: usize,
    proposed_minutes: i64,
}
impl Jobs<'_> {
    fn baseline(&self, worker: &Worker, models: &Models<'_>) -> DurationRange {
        if worker.samples[1] == 0 {
            return DurationRange::default();
        }
        let mut total = DurationRange {
            middle: Some(0),
            minimum: Some(0),
            maximum: Some(0),
        };
        for row in &worker.rows[1] {
            let category = self
                .observed
                .get(row)
                .copied()
                .flatten()
                .unwrap_or_default();
            total.add(models.estimate(category).0, 1);
        }
        total
    }

    fn adjusted(&self, before: DurationRange, models: &Models<'_>) -> DurationRange {
        let mut total = before;
        for category in &self.removed {
            total.add(models.estimate(category).0, -1);
        }
        if self.proposals > 0 {
            // A proposed intervention has one explicit duration and no range.
            total.add(
                DurationRange {
                    middle: Some(self.proposed_minutes),
                    ..DurationRange::default()
                },
                1,
            );
        }
        total.nonnegative()
    }
}

struct Projection<'a> {
    date: NaiveDate,
    jobs: BTreeMap<&'a str, Jobs<'a>>,
}
impl<'a> Projection<'a> {
    fn new(scenario: &'a Value, tickets: &'a [Value], skip: Option<&str>) -> Local<Self> {
        let date = super::date(scenario)?;
        let assignments = scenario["assignments"]
            .as_array()
            .filter(|v| v.len() <= 5000)
            .ok_or(BAD)?;
        let mut changes = BTreeMap::new();
        for a in assignments {
            let key = a["ticketKey"].as_str().ok_or(INVALID)?;
            if Some(key) != skip && changes.insert(key, a).is_some() {
                return Err(INVALID);
            }
        }

        // Join once. An assignment referring to an absent ticket is ignored.
        let mut jobs: BTreeMap<&str, Jobs<'a>> = BTreeMap::new();
        for ticket in tickets {
            let key = ticket["key"].as_str().ok_or(UNKNOWN)?;
            let assignment = changes.get(key).copied();
            if ticket["activeKnown"] == true {
                let row = ticket["sourceIndex"]
                    .as_u64()
                    .and_then(|i| usize::try_from(i).ok())
                    .ok_or(UNKNOWN)?;
                let category = ticket["category"].as_str().unwrap_or_default();
                let mut owners = BTreeSet::new();
                for person in ticket["currentTechnicians"]
                    .as_array()
                    .into_iter()
                    .flatten()
                    .filter_map(Value::as_str)
                {
                    if !owners.insert(person) {
                        continue;
                    }
                    let current = jobs.entry(person).or_default();
                    current
                        .observed
                        .entry(row)
                        .and_modify(|v| *v = None)
                        .or_insert(Some(category));
                    if assignment.is_some() {
                        current.removed.push(category)
                    }
                }
            }
            if let Some(change) = assignment {
                let recipient = change["technicianKey"].as_str().ok_or(INVALID)?;
                let minutes = change["estimatedMinutes"]
                    .as_i64()
                    .filter(|v| (1..=10080).contains(v))
                    .ok_or(INVALID)?;
                let current = jobs.entry(recipient).or_default();
                current.proposals += 1;
                current.proposed_minutes += minutes;
            }
        }
        Ok(Self { date, jobs })
    }
}

fn unknown(worker: &Worker) -> bool {
    worker.samples[1] < worker.rows[0].len()
}

pub(super) fn loads(
    activity: &Activity,
    book: &Book,
    scenario: &Value,
    tickets: &[Value],
) -> Local<Vec<Value>> {
    let plan = Projection::new(scenario, tickets, None)?;
    let mut workers = activity.people.values().collect::<Vec<_>>();
    workers.sort_by(|x, y| by_text(&x.name, &y.name));
    let empty = Jobs::default();
    let mut rows = Vec::new();
    for worker in workers.into_iter().take(2000) {
        let pref = book.workload_preference(&worker.identity)?;
        let capacity = prefs::capacities(&pref, plan.date)?[2];
        let work = plan.jobs.get(worker.identity.as_str()).unwrap_or(&empty);
        let models = Models::read(&pref);
        let before = work.baseline(worker, &models);
        let after = work.adjusted(before, &models);
        let coverage = if before.middle.is_none() {
            "Actifs ou durée déclarée indisponibles".to_owned()
        } else if !activity.complete || unknown(worker) {
            format!("{MODEL} · couverture partielle")
        } else {
            MODEL.to_owned()
        };
        rows.push(json!({"technician":worker.name, "beforeMinutes":before.middle, "afterMinutes":after.middle,
            "capacityMinutes":capacity, "proposedTickets":work.proposals, "coverage":coverage,
            "beforeMinimumMinutes":before.minimum, "beforeMaximumMinutes":before.maximum,
            "afterMinimumMinutes":after.minimum, "afterMaximumMinutes":after.maximum}));
    }
    Ok(rows)
}

fn normalized(text: &str) -> String {
    text.trim()
        .split(' ')
        .filter(|s| !s.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
        .to_uppercase()
}
fn labels(pref: &Value, field: &str) -> impl Iterator<Item = String> {
    pref[field]
        .as_array()
        .into_iter()
        .flatten()
        .filter_map(Value::as_str)
        .map(normalized)
}

struct Ranked<'a> {
    available: bool,
    score: usize,
    name: &'a str,
    candidate: Value,
    estimate: Value,
}

struct Criteria<'a> {
    territory: &'a str,
    category: &'a str,
    skills: Vec<String>,
    complete: bool,
}

impl Criteria<'_> {
    fn rank<'a>(
        &self,
        worker: &'a Worker,
        work: &Jobs<'_>,
        pref: &Value,
        capacity: Option<u32>,
    ) -> Ranked<'a> {
        let models = Models::read(pref);
        let before = work.baseline(worker, &models);
        let load = work.adjusted(before, &models).middle;
        let (duration, source) = models.estimate(self.category);

        // A missing capacity or estimate is reported, not equated to an
        // explicit absence. A zero capacity alone rules out availability.
        let mut evidence = vec![if capacity == Some(0) {
            "Indisponibilité déclarée à cette date".to_owned()
        } else {
            "Aucune indisponibilité déclarée à cette date ; présence non vérifiée".to_owned()
        }];
        let declared = labels(pref, "skills").collect::<BTreeSet<_>>();
        let missing = self
            .skills
            .iter()
            .map(String::as_str)
            .filter(|s| !declared.contains(*s))
            .collect::<Vec<_>>();
        let available = capacity != Some(0) && missing.is_empty();
        let mut score = 20 * (self.skills.len() - missing.len());
        evidence.push(if self.skills.is_empty() {
            "Aucune compétence exigée dans ce scénario".to_owned()
        } else if missing.is_empty() {
            "Compétences demandées déclarées".to_owned()
        } else {
            format!("Compétences non déclarées : {}", missing.join(", "))
        });

        let explanation = match source {
            None => GENERIC.to_owned(),
            Some(category) => format!(
                "Modèle déclaré pour la catégorie « {category} » ; estimation, pas une durée mesurée"
            ),
        };
        let bound = |m: Option<i64>| m.map_or_else(|| "?".to_owned(), |v| v.to_string());
        evidence.push(match duration.middle {
            Some(n) => format!(
                "{explanation} · intervention {n} min ({}–{})",
                bound(duration.minimum),
                bound(duration.maximum)
            ),
            None => format!("{explanation} · durée indisponible"),
        });

        let territory = normalized(self.territory);
        let sector = if self.territory.is_empty() {
            "Localisation du ticket indisponible"
        } else if labels(pref, "primaryTerritories").any(|v| v == territory) {
            score += 40;
            "Secteur principal déclaré"
        } else if labels(pref, "backupTerritories").any(|v| v == territory) {
            score += 20;
            "Secteur de remplacement déclaré"
        } else {
            "Secteur non déclaré"
        };
        evidence.push(sector.to_owned());

        if let (Some(load), Some(limit)) = (load, capacity.filter(|n| *n > 0)) {
            // Match Math.Round's midpoint-to-even rule and operation order.
            let fraction = load as f64 / f64::from(limit);
            score += (20.0 * (1.0 - fraction).max(0.0)).round_ties_even() as usize;
            evidence.push(format!("Charge indicative {} min / capacité déclarée {} min ; modèles par catégorie quand le ticket est identifié, sinon estimation générale",
                grouped(load as usize),grouped(limit as usize)));
        } else {
            evidence.push("Charge ou capacité en minutes non renseignée".to_owned())
        }
        if !self.complete {
            evidence.push("Relevé partiel ou non confirmé".to_owned())
        }
        if unknown(worker) {
            evidence.push("Statuts inconnus exclus de l’estimation".to_owned())
        }
        if capacity == Some(0) {
            evidence.push("Capacité déclarée nulle".to_owned())
        }
        Ranked {
            available,
            score,
            name: &worker.name,
            candidate: json!({"technicianKey":worker.identity,"name":worker.name,"availableForScenario":available,
                "score":score,"estimatedLoadMinutes":load,"capacityMinutes":capacity,"evidence":evidence.join(" · ")}),
            estimate: json!({"technicianKey":worker.identity,"estimate":{"minutes":duration.middle,
              "minimumMinutes":duration.minimum,"maximumMinutes":duration.maximum,"evidence":explanation}}),
        }
    }
}

pub(super) fn recommend(
    activity: &Activity,
    book: &Book,
    scenario: &Value,
    tickets: &[Value],
    ticket: &Value,
    skills: &[String],
) -> Local<Value> {
    let key = ticket["key"].as_str().ok_or(UNKNOWN)?;
    let plan = Projection::new(scenario, tickets, Some(key))?;
    let mut seen = BTreeSet::new();
    let criteria = Criteria {
        territory: ticket["territory"].as_str().unwrap_or_default(),
        category: ticket["category"].as_str().unwrap_or_default(),
        skills: skills
            .iter()
            .map(|s| normalized(s))
            .filter(|s| !s.is_empty() && seen.insert(s.clone()))
            .collect(),
        complete: activity.complete,
    };
    let empty = Jobs::default();
    let mut ranked = Vec::new();
    for worker in activity.people.values() {
        let pref = book.workload_preference(&worker.identity)?;
        let capacity = prefs::capacities(&pref, plan.date)?[2];
        let work = plan.jobs.get(worker.identity.as_str()).unwrap_or(&empty);
        ranked.push(criteria.rank(worker, work, &pref, capacity))
    }
    ranked.sort_by(|x, y| {
        y.available
            .cmp(&x.available)
            .then_with(|| y.score.cmp(&x.score))
            .then_with(|| by_text(x.name, y.name))
    });
    let (recommendations, estimates): (Vec<_>, Vec<_>) = ranked
        .into_iter()
        .take(2000)
        .map(|r| (r.candidate, r.estimate))
        .unzip();
    Ok(
        json!({"ticket":ticket,"date":scenario["date"],"recommendations":recommendations,"estimates":estimates}),
    )
}
