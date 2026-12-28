//! Dashboard and opt-in per-scope incident journal. Input is a verified harvest,
//! never a filtered search or an HTML fragment. No writes to GLPI.
#[cfg(windows)]
pub mod storage;
use glpi_pilot::{context::plain, permissions::Role};
use serde::{Deserialize, Serialize};
use std::collections::{HashSet, VecDeque};
use std::fmt::Write;
use std::sync::Arc;
type Result<T> = std::result::Result<T, &'static str>;
pub const HELP: &str = "Indicateurs de la collecte entière. Les règles et incidents restent en mémoire sauf en cas d’ouverture du journal chiffré.";
pub const RULE_HELP: &str = "Nom ; mesure ; opérateur (gt gte lt lte) ; seuil ; mode (value delta percent) ; relevés consécutifs ; minimum ; retour facultatif\r\nExemple • File;active;gte;10;value;2;1;7\r\nMême nom pour modifier. Pour retirer • retirer;File";
pub const ACTION_HELP: &str = "Saisissez le numéro de l’alerte. Pour reporter, ajoutez la durée en minutes (5 à 10 080). Pour résoudre, ajoutez le motif. Exemple • 2;Incident traité";
const INVALID: &str =
    "Une règle d’alerte possède un nom, une mesure, un seuil ou un échantillon invalide.";
const RECOVERY: &str = "Choisissez entre 1 et 20 relevés. Le seuil de retour doit être strictement du côté normal du seuil de déclenchement.";
const MISSING: &str = "Alerte introuvable.";
const INCOMPLETE: &str = "Relevé incomplet ou périmètre non confirmé : état précédent conservé.";
const HIDDEN: &str = "Indéterminée";
const TRIGGER: &str = "Déclenchée";
pub const METRICS: [(&str, &str); 9] = [
    ("total", "Relevé"),
    ("active", "Actifs"),
    ("new", "Nouveaux"),
    ("processing", "En cours"),
    ("pending", "En attente"),
    ("resolved", "Résolus"),
    ("closed", "Clos"),
    ("unknown-status", "Statuts non classés"),
    ("completed-share", "Part résolue ou close (%)"),
];
pub(crate) fn status(text: &str) -> u8 {
    let words = plain(text);
    let token = words
        .split(|c: char| !c.is_alphanumeric())
        .filter(|s| !s.is_empty())
        .collect::<Vec<_>>()
        .join(" ");
    match token.as_str() {
        "1" | "nouveau" | "new" => 1,
        "2" | "en cours attribue" | "processing assigned" | "assigned" | "attribue" => 2,
        "3" | "en cours planifie" | "processing planned" | "planned" | "planifie" => 3,
        "4" | "en attente" | "pending" | "waiting" => 4,
        "5" | "resolu" | "solved" | "resolved" => 5,
        "6" | "clos" | "closed" | "cloture" => 6,
        _ => 0,
    }
}
struct Metric {
    value: Option<f64>,
    sample: usize,
    rows: Arc<[usize]>,
}
pub struct Sample {
    run: u64,
    complete: bool,
    ids: Vec<u64>,
    metrics: Vec<Metric>,
}
impl Sample {
    pub fn cohort(&self, key: &str) -> Result<&[usize]> {
        if !self.complete {
            return Err(INCOMPLETE);
        }
        let i = METRICS[..8]
            .iter()
            .position(|m| m.0 == key)
            .ok_or("Cohorte inconnue.")?;
        let metric = &self.metrics[i];
        metric
            .value
            .ok_or("Statuts indisponibles pour cette cohorte.")?;
        Ok(&metric.rows)
    }

    pub fn new<'a>(
        run: u64,
        complete: bool,
        has_status: bool,
        rows: impl Iterator<Item = (u64, &'a str)>,
    ) -> Self {
        let (ids, codes): (Vec<_>, Vec<_>) = rows.map(|(id, text)| (id, status(text))).unzip();
        let known = codes.iter().filter(|&&c| c != 0).count();
        let metrics = METRICS
            .iter()
            .map(|&(key, _)| {
                let available = match key {
                    "total" => true,
                    "unknown-status" => has_status,
                    "completed-share" => has_status && known > 0,
                    _ => has_status && (codes.is_empty() || known > 0),
                };
                let sample = if matches!(key, "total" | "unknown-status") {
                    codes.len()
                } else {
                    known
                };
                let rows: Arc<[usize]> = codes
                    .iter()
                    .enumerate()
                    .filter_map(|(i, &s)| {
                        let keep = match key {
                            "total" => true,
                            "active" => matches!(s, 1..=4),
                            "new" => s == 1,
                            "processing" => matches!(s, 2 | 3),
                            "pending" => s == 4,
                            "resolved" => s == 5,
                            "closed" => s == 6,
                            "unknown-status" => s == 0,
                            "completed-share" => s >= 5,
                            _ => false,
                        };
                        (available && keep).then_some(i)
                    })
                    .collect();
                let value = available.then(|| {
                    if key == "completed-share" {
                        100.0 * rows.len() as f64 / known as f64
                    } else {
                        rows.len() as f64
                    }
                });
                Metric {
                    value,
                    sample,
                    rows,
                }
            })
            .collect();
        Self {
            run,
            complete,
            ids,
            metrics,
        }
    }
    fn report(&self) -> String {
        let mut out = String::from(HELP);
        if !self.complete {
            out.push_str(
                "\r\nTotal non vérifié. Les règles exigeant un relevé complet sont suspendues.",
            )
        }
        for ((key, name), m) in METRICS.iter().zip(&self.metrics) {
            let v = m
                .value
                .map_or("Indisponible".to_string(), |x| format!("{x:.2}"));
            let _ = write!(out, "\r\n{name} • {v} • {key} • échantillon {}", m.sample);
        }
        out
    }
}
#[derive(Clone, PartialEq, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Rule {
    name: String,
    metric: usize,
    op: String,
    threshold: f64,
    mode: String,
    repeats: u8,
    min: usize,
    recovery: Option<f64>,
}
impl Rule {
    fn parse(fields: &[&str]) -> Result<Self> {
        let [name, key, op, threshold, mode, repeats, min, rest @ ..] = fields else {
            return Err(RULE_HELP);
        };
        let num = |s: &str| {
            s.replace(',', ".")
                .parse::<f64>()
                .ok()
                .filter(|x| x.is_finite() && x.abs() <= 1e12)
        };
        if name.trim().is_empty()
            || name.encode_utf16().count() > 120
            || name.contains(['\r', '\n'])
            || !matches!(*op, "gt" | "gte" | "lt" | "lte")
            || !matches!(*mode, "value" | "delta" | "percent")
        {
            return Err(INVALID);
        }
        let metric = METRICS.iter().position(|(k, _)| k == key).ok_or(INVALID)?;
        let min = min
            .parse::<usize>()
            .ok()
            .filter(|x| *x <= 1_000_000)
            .ok_or(INVALID)?;
        let threshold = num(threshold).ok_or(INVALID)?;
        let repeats = repeats
            .parse::<u8>()
            .ok()
            .filter(|n| (1..=20).contains(n))
            .ok_or(RECOVERY)?;
        let recovery = match rest {
            [] | [""] => None,
            [r] => Some(
                num(r)
                    .filter(|&v| {
                        if op.starts_with('g') {
                            v < threshold
                        } else {
                            v > threshold
                        }
                    })
                    .ok_or(RECOVERY)?,
            ),
            _ => return Err(INVALID),
        };
        Ok(Self {
            name: name.to_string(),
            metric,
            op: op.to_string(),
            threshold,
            mode: mode.to_string(),
            repeats,
            min,
            recovery,
        })
    }
    fn triggered(&self, v: f64) -> bool {
        match self.op.as_str() {
            "gt" => v > self.threshold,
            "gte" => v >= self.threshold,
            "lt" => v < self.threshold,
            _ => v <= self.threshold,
        }
    }
}
#[derive(Clone, Default, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Observation {
    run: u64,
    base: Option<f64>,
    streak: u8,
}
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Event {
    action: String,
    detail: String,
}
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Incident {
    id: usize,
    rule: Rule,
    run: u64,
    active: bool,
    ack: bool,
    until: u64,
    eval: String,
    occurrences: usize,
    value: f64,
    #[serde(skip)]
    rows: Arc<[usize]>,
    contributors: Vec<u64>,
    added: Vec<u64>,
    truncated: bool,
    count: Option<usize>,
    events: VecDeque<Event>,
}
impl Incident {
    fn state(&self, now: u64) -> &str {
        if !self.active || self.eval == HIDDEN {
            &self.eval
        } else if self.until > now {
            "Reportée"
        } else if self.ack {
            "Prise en compte"
        } else {
            "À traiter"
        }
    }
    fn record(&mut self, action: &'static str, detail: String) {
        if self.events.len() == 100 {
            self.events.pop_front();
        }
        self.events.push_back(Event {
            action: action.into(),
            detail,
        });
    }
    fn update(&mut self, s: &Sample, m: &Metric, value: f64) {
        self.run = s.run;
        self.value = value;
        self.rows = m.rows.clone();
        if !self.rule.triggered(value) {
            if self.rule.recovery.is_some_and(|r| {
                if self.rule.op.starts_with('g') {
                    value >= r
                } else {
                    value <= r
                }
            }) {
                self.eval = "En attente de retour à la normale".into();
            } else {
                self.active = false;
                self.eval = "Retour sous le seuil".into();
                self.record("Résolution automatique", String::new());
            }
            return;
        }
        self.occurrences += 1;
        self.eval = TRIGGER.into();
        // Harvest guarantees distinct, positive ticket IDs. Keep source order.
        let old: HashSet<_> = self.contributors.iter().copied().collect();
        let ids = m.rows.iter().map(|&i| s.ids[i]);
        let additions = ids.clone().filter(|id| !old.contains(id));
        self.count = (!self.truncated).then(|| additions.clone().count());
        self.added = additions.take(500).collect();
        self.truncated = m.rows.len() > 20_000;
        self.contributors = ids.take(20_000).collect();
    }
}
#[derive(Clone, Default, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Board {
    rules: Vec<(Rule, Observation)>,
    incidents: Vec<Incident>,
    serial: usize,
    notices: VecDeque<(u64, Vec<String>)>,
}
impl Board {
    fn save(&mut self, rules: Vec<Rule>) -> Result<()> {
        if rules.len() > 50 {
            return Err("Conservez au maximum 50 règles d’alerte.");
        }
        let mut names = HashSet::new();
        if rules.iter().any(|r| !names.insert(&r.name)) {
            return Err("Les identifiants d’alertes doivent être uniques.");
        }
        for i in self
            .incidents
            .iter_mut()
            .filter(|i| i.active && !rules.contains(&i.rule))
        {
            i.active = false;
            i.eval = "Règle retirée ou modifiée".into();
        }
        self.rules = rules
            .into_iter()
            .map(|r| {
                let observation = self
                    .rules
                    .iter_mut()
                    .find(|(old, _)| old == &r)
                    .map(|(_, obs)| std::mem::take(obs))
                    .unwrap_or_default();
                (r, observation)
            })
            .collect();
        Ok(())
    }
    fn configure(&mut self, line: &str) -> Result<()> {
        let fields: Vec<_> = line.split(';').map(str::trim).collect();
        let mut rules: Vec<_> = self.rules.iter().map(|(r, _)| r.clone()).collect();
        if let ["retirer", name] = fields.as_slice() {
            let index = rules
                .iter()
                .position(|r| r.name == *name)
                .ok_or("Règle introuvable.")?;
            rules.remove(index);
        } else {
            let rule = Rule::parse(&fields)?;
            if let Some(old) = rules.iter_mut().find(|r| r.name == rule.name) {
                *old = rule
            } else {
                rules.push(rule)
            }
        }
        self.save(rules)
    }
    fn evaluate(&mut self, s: &Sample) -> usize {
        let mut created = 0;
        let mut notices = Vec::new();
        for (r, obs) in &mut self.rules {
            if obs.run >= s.run {
                continue;
            }
            obs.run = s.run;
            let m = &s.metrics[r.metric];
            let mut existing = self
                .incidents
                .iter_mut()
                .rev()
                .find(|i| i.active && i.rule == *r);
            let measure = if !s.complete {
                Err(INCOMPLETE)
            } else if m.value.is_none() {
                Err("Mesure indisponible : état précédent conservé.")
            } else if m.sample < r.min {
                Err("Échantillon inférieur au minimum : état précédent conservé.")
            } else {
                let value = m.value.unwrap();
                let base = obs.base.replace(value);
                match r.mode.as_str(){
                    "delta"=>base.map(|b|value-b),
                    "percent"=>base.filter(|b|*b!=0.).map(|b|100.*(value-b)/b.abs()),
                    _=>Some(value),
                }.filter(|v|v.is_finite()).ok_or("Variation indisponible : aucun relevé antérieur comparable, ou base de pourcentage nulle.")
            };
            let value = match measure {
                Err(reason) => {
                    obs.streak = 0;
                    notices.push(format!("{} • {reason}", r.name));
                    if let Some(i) = existing {
                        i.eval = HIDDEN.into();
                        i.run = s.run;
                        i.rows = Arc::default()
                    }
                    continue;
                }
                Ok(v) => v,
            };
            if existing.is_none() && r.triggered(value) {
                obs.streak += 1;
                if obs.streak < r.repeats {
                    continue;
                }
                self.serial += 1;
                let mut i = Incident {
                    id: self.serial,
                    rule: r.clone(),
                    run: s.run,
                    active: true,
                    ack: false,
                    until: 0,
                    eval: TRIGGER.into(),
                    occurrences: 0,
                    value,
                    rows: Arc::default(),
                    contributors: vec![],
                    added: vec![],
                    truncated: false,
                    count: None,
                    events: VecDeque::new(),
                };
                i.record("Ouverture", String::new());
                self.incidents.push(i);
                created += 1;
                existing = self.incidents.last_mut();
            }
            obs.streak = 0;
            if let Some(i) = existing {
                i.update(s, m, value)
            }
        }
        if !notices.is_empty() {
            if let Some((_, last)) = self.notices.back_mut().filter(|(run, _)| *run == s.run) {
                last.extend(notices);
                last.truncate(50)
            } else {
                if self.notices.len() == 100 {
                    self.notices.pop_front();
                }
                self.notices.push_back((s.run, notices));
            }
        }
        // Old rows cannot be opened against a newer harvest. Bound retained contributors too.
        let mut stored = 0;
        for i in self.incidents.iter_mut().rev() {
            stored += i.contributors.len() + i.added.len() + i.rows.len();
            if i.run < s.run && !i.active && stored > 1_100_000 {
                i.rows = Arc::default();
                i.contributors = vec![];
                i.added = vec![];
                i.truncated = true
            }
        }
        while self.incidents.len() > 1000 {
            if let Some(n) = self.incidents.iter().position(|i| !i.active) {
                self.incidents.remove(n);
            } else {
                break;
            }
        }
        created
    }
    fn act(&mut self, op: usize, id: usize, arg: &str, now: u64) -> Result<()> {
        if op == 9 && !(3..=1000).contains(&arg.trim().encode_utf16().count()) {
            return Err("Précisez un motif de résolution entre 3 et 1 000 caractères.");
        }
        let Some(i) = self.incidents.iter_mut().find(|i| i.id == id) else {
            return Ok(());
        };
        match op {
            7 => {
                i.ack = true;
                i.record("Prise en compte", "Action locale".into())
            }
            8 => {
                let minutes = if arg.is_empty() {
                    60
                } else {
                    arg.parse::<u64>()
                        .ok()
                        .filter(|m| (5..=10080).contains(m))
                        .ok_or(ACTION_HELP)?
                };
                i.until = now.saturating_add(minutes * 60);
                i.record("Report", format!("{minutes} min"))
            }
            9 => {
                i.active = false;
                i.eval = "Résolue localement".into();
                i.record("Résolution manuelle", arg.trim().to_owned())
            }
            _ => return Err(ACTION_HELP),
        }
        // MutateIncident serializes the whole document, whose Rows are JsonIgnore.
        for item in &mut self.incidents {
            item.rows = Arc::default()
        }
        Ok(())
    }
    fn journal(&self, now: u64) -> String {
        let mut out = String::from(HELP);
        for (r, obs) in &self.rules {
            let _ = write!(
                out,
                "\r\n{} • {} {} {} • {} • série {}/{} • minimum {} • retour {}",
                r.name,
                METRICS[r.metric].0,
                r.op,
                r.threshold,
                r.mode,
                obs.streak,
                r.repeats,
                r.min,
                r.recovery.map_or("—".to_owned(), |v| v.to_string())
            );
        }
        if let Some((run, reasons)) = self.notices.back() {
            let _ = write!(
                out,
                "\r\nDernière suspension au relevé {run}\r\n{}",
                reasons.join("\r\n")
            );
        }
        for i in self.incidents.iter().rev() {
            let _ = write!(
                out,
                "\r\n#{} • {} • {} • {} • {:.2} • {} occurrence(s) • {} nouveau(x)",
                i.id,
                i.rule.name,
                i.state(now),
                i.eval,
                i.value,
                i.occurrences,
                i.count.map_or("indéterminé".to_owned(), |n| n.to_string())
            );
        }
        out
    }
    fn details(&self, id: usize, s: &Sample) -> Result<String> {
        let i = self.incidents.iter().find(|i| i.id == id).ok_or(MISSING)?;
        if i.run != s.run {
            return Err("Chargez le relevé associé à cette alerte.");
        }
        let mut out = format!("Alerte #{id} • {} • {} ligne(s)", i.rule.name, i.rows.len());
        for &row in i.rows.iter().take(500) {
            let _ = write!(out, "\r\nLigne {} • ticket #{}", row + 1, s.ids[row]);
        }
        for event in &i.events {
            let _ = write!(out, "\r\n{} {}", event.action, event.detail);
        }
        for (label, list) in [("Contributeurs", &i.contributors), ("Nouveaux", &i.added)] {
            let _ = write!(
                out,
                "\r\n{label} • {} affiché(s) sur {}",
                list.len().min(500),
                list.len()
            );
            for id in list.iter().take(500) {
                let _ = write!(out, " #{id}");
            }
        }
        if i.rows.len() > 500 || i.truncated || i.count.is_some_and(|v| v > 500) {
            out.push_str("\r\nListe limitée.")
        }
        Ok(out)
    }
    pub fn command(
        &mut self,
        role: Role,
        s: &Sample,
        op: usize,
        input: &str,
        now: u64,
    ) -> Result<String> {
        if role == Role::User {
            return Err("Cette opération nécessite le profil Technicien ou Administrateur.");
        }
        match op {
            4 => return Ok(s.report()),
            5 => self.configure(input)?,
            6 => {
                self.evaluate(s);
            }
            7..=10 => {
                let (id, arg) = input.split_once(';').unwrap_or((input, ""));
                let id = id.trim().parse().map_err(|_| ACTION_HELP)?;
                if op == 10 {
                    return self.details(id, s);
                }
                if !self.incidents.iter().any(|i| i.id == id && i.active) {
                    return Err(MISSING);
                }
                self.act(op, id, arg.trim(), now)?;
            }
            11 => (),
            _ => return Err(HELP),
        }
        Ok(self.journal(now))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use crate::update::Policy;
    use serde_json::{Value, json};
    fn reference() -> Value {
        serde_json::from_str(include_str!("../../parity/alerts.json")).unwrap()
    }
    fn sample(n: u64, active: usize, complete: bool) -> Sample {
        Sample::new(
            n,
            complete,
            true,
            std::iter::repeat_n("Nouveau", active)
                .chain(["Clos"])
                .enumerate()
                .map(|(i, s)| (10 + i as u64, s)),
        )
    }
    fn error<T>(out: Result<T>) -> &'static str {
        out.err().unwrap_or_default()
    }
    #[test]
    fn pinned_operator_policy_and_errors() {
        use glpi_pilot::permissions::{Profile, Refusal, Session, Source};
        let oracle = reference();
        assert_eq!(oracle["pin"], "b8b521dc998dc695e1e393f50fa58309617747ce");
        let rights = oracle["rights"].as_array().unwrap();
        assert_eq!(rights.len(), 48);
        for row in rights {
            let role = Role::parse(row["role"].as_str().unwrap()).unwrap();
            let name = row["name"].as_str().unwrap();
            let session = Session {
                profile: Profile::from_assignment(Some((role, role, false)), None),
                source: Source::Live,
                portal: None,
                locked: false,
                test_mode: false,
                historical: false,
                unsaved_site_changes: false,
            };
            let got = match session.check_operator_operation(&[name], name) {
                Ok(()) => "",
                Err(Refusal::TechnicalProfileRequired) => {
                    "Cette opération nécessite le profil Technicien ou Administrateur."
                }
                other => panic!("{name} {other:?}"),
            };
            assert_eq!(got, row["error"], "{role:?} {name}");
        }
        let r = Rule::parse(&["File", "active", "gte", "2", "value", "2", "1", "1"]).unwrap();
        let mut b = Board::default();
        let errors = [
            error(b.save(vec![r.clone(); 2])),
            error(b.configure(" ;active;gt;0;value;1;1")),
            error(b.configure("File;active;gt;0;value;1;1;0")),
            error(b.save(vec![r; 51])),
            error(b.act(9, 99, " a ", 0)),
            error(Policy::parse("oui")),
            error(Policy::parse(&format!("non;{}", "g".repeat(64)))),
            error(Policy::parse(&format!("oui;{}", "A".repeat(64)))),
        ];
        assert_eq!(json!(errors), oracle["errors"]);
        assert!(b.rules.is_empty());
        let trust = oracle["trust"].as_array().unwrap();
        assert_eq!(trust.len(), 64);
        for row in trust {
            let p = Policy {
                require_signature: row["required"].as_bool().unwrap(),
                trusted_publisher_sha256: row["publisher"].as_str().unwrap().into(),
            };
            let result = p.trust(
                row["status"].as_str().unwrap(),
                row["cert"].as_str().unwrap(),
            );
            assert_eq!(result.err().unwrap_or_default(), row["error"], "{row}");
        }
        assert!(
            Policy::default()
                .description()
                .contains("Installation désactivée")
        );
        println!("C# / Rust • 48 contrôles du profil, 8 validations et 64 décisions de confiance");
    }
    #[test]
    fn pinned_status_contributors_and_samples() {
        for case in reference()["measures"].as_array().unwrap() {
            let s = Sample::new(
                1,
                true,
                true,
                case["labels"]
                    .as_array()
                    .unwrap()
                    .iter()
                    .enumerate()
                    .map(|(i, v)| (i as u64 + 1, v.as_str().unwrap())),
            );
            assert_eq!(case["metrics"].as_array().unwrap().len(), METRICS.len());
            for (i, m) in s.metrics.iter().enumerate() {
                let expected = &case["metrics"][i];
                assert_eq!(METRICS[i].0, expected["Key"]);
                assert_eq!(m.value, expected["Value"].as_f64());
                assert_eq!(m.sample, expected["sample"]);
                assert_eq!(json!(&*m.rows), expected["Rows"]);
            }
        }
        println!("C# / Rust • 27 mesures, échantillons et lignes");
    }
    #[test]
    fn pinned_incident_lifecycle() {
        let mut b = Board::default();
        b.configure("File;active;gte;2;value;2;1;1").unwrap();
        let oracle = reference();
        let states = oracle["history"].as_array().unwrap();
        assert_eq!(states.len(), 20);
        for step in states {
            let action = step["action"].as_str().unwrap();
            let mut created = 0;
            match action {
                "ack" => b.act(7, 1, "", 100).unwrap(),
                "snooze" => b.act(8, 1, "60", 100).unwrap(),
                "resolve" => b.act(9, 2, "Résolu", 100).unwrap(),
                "remove" => b.configure("retirer;File").unwrap(),
                _ => {
                    let n = action.strip_prefix('r').unwrap().parse().unwrap();
                    if n == 10 {
                        b.configure("File;active;gte;1;delta;1;1").unwrap()
                    }
                    if n == 20 {
                        b.configure("File;active;gte;50;percent;1;1").unwrap()
                    }
                    let active = match n {
                        1 | 7 | 11 | 21 => 2,
                        2 | 8 | 12 | 22 => 3,
                        3 => 4,
                        4 => 1,
                        5 | 6 | 10 | 20 => 0,
                        _ => panic!(),
                    };
                    created = b.evaluate(&sample(n, active, n != 5));
                }
            }
            assert_eq!(created, step["created"], "{action}");
            assert_eq!(b.notices.len(), step["suspended"], "{action}");
            let incidents = step["incidents"].as_array().unwrap();
            assert_eq!(b.incidents.len(), incidents.len(), "{action}");
            for (i, expected) in b.incidents.iter().zip(incidents) {
                assert_eq!(i.state(100), expected["State"], "{action}");
                assert_eq!(i.eval, expected["Evaluation"]);
                assert_eq!(i.occurrences, expected["Occurrences"]);
                assert_eq!(Some(i.value), expected["Value"].as_f64());
                assert_eq!(json!(&*i.rows), expected["Rows"], "{action}");
                let ids = |v: &[u64]| json!(v.iter().map(u64::to_string).collect::<Vec<_>>());
                assert_eq!(ids(&i.contributors), expected["ContributorIds"]);
                assert_eq!(ids(&i.added), expected["NewContributorIds"]);
                assert_eq!(json!(i.count), expected["NewContributorCount"]);
                assert_eq!(
                    json!(i.events.iter().map(|x| &x.action).collect::<Vec<_>>()),
                    expected["actions"]
                );
            }
        }
        println!("C# / Rust • 20 étapes du journal avec états, lignes et contributeurs");
    }
    #[test]
    fn native_controls_check_before_mutation() {
        let mut b = Board::default();
        let s = sample(1, 2, true);
        for op in 4..=11 {
            assert!(
                b.command(Role::User, &s, op, "File;active;gt;0;value;1;1", 10)
                    .is_err()
            );
        }
        assert!(b.rules.is_empty());
        let mut run = |op, arg| b.command(Role::Tech, &s, op, arg, 10);
        assert!(run(4, "").unwrap().contains("Actifs • 2"));
        run(5, "File;active;gt;0;value;1;1").unwrap();
        assert!(run(6, "").unwrap().contains("À traiter"));
        assert!(run(10, "1").unwrap().contains("#10 #11"));
        assert!(run(8, "1;4").is_err());
        assert!(run(7, "1").unwrap().contains("Prise en compte"));
        assert!(run(8, "1;5").unwrap().contains("Reportée"));
        assert_eq!(b.incidents[0].state(310), "Prise en compte");
        assert!(b.details(1, &sample(2, 2, true)).is_err());
        assert!(b.command(Role::Admin, &s, 9, "1;ok", 10).is_err());
        b.command(Role::Admin, &s, 9, "1;Résolu", 10).unwrap();
        assert!(
            b.command(Role::Admin, &s, 11, "", 10)
                .unwrap()
                .contains("Résolue localement")
        );
        assert_eq!(b.evaluate(&s), 0);
    }
    #[test]
    fn missing_scope_unknown_column_and_streak_break() {
        let mut b = Board::default();
        b.configure("File;active;lt;4;value;2;1;5").unwrap();
        assert_eq!(b.evaluate(&sample(1, 2, true)), 0);
        assert_eq!(b.evaluate(&sample(2, 1, false)), 0);
        assert_eq!(b.evaluate(&sample(3, 2, true)), 0);
        assert_eq!(b.evaluate(&sample(2, 2, true)), 0);
        assert_eq!(b.evaluate(&sample(4, 3, true)), 1);
        b.evaluate(&sample(5, 5, true));
        assert!(b.incidents[0].active);
        b.evaluate(&Sample::new(6, true, false, [(2, "")].into_iter()));
        assert_eq!(b.incidents[0].state(0), HIDDEN);
        b.evaluate(&sample(7, 6, true));
        assert!(!b.incidents[0].active);
    }
}
#[cfg(test)]
mod limits {
    use super::*;
    #[test]
    fn cap_new_contributors_and_reject_replays() {
        let mut b = Board::default();
        b.configure("File;pending;gte;1;value;1;0").unwrap();
        let first = Sample::new(1, true, true, (1..=20001).map(|id| (id, "En attente")));
        assert_eq!(b.evaluate(&first), 1);
        let i = &b.incidents[0];
        assert!(i.truncated);
        assert_eq!(i.contributors.len(), 20000);
        assert_eq!(i.added.len(), 500);
        assert_eq!(i.count, Some(20001));
        assert_eq!(b.evaluate(&first), 0);
        assert_eq!(b.incidents[0].occurrences, 1);
        let next = Sample::new(
            2,
            true,
            true,
            [(20555, "4"), (2, "4"), (23000, "4")].into_iter(),
        );
        b.evaluate(&next);
        let i = &b.incidents[0];
        assert_eq!(i.added, [20555, 23000]);
        assert_eq!(i.count, None);
        assert_eq!(i.occurrences, 2);
    }
    #[test]
    fn a_rejected_rule_never_changes_the_active_incident() {
        let mut b = Board::default();
        b.configure("File;active;gt;0;value;1;1").unwrap();
        let s = Sample::new(1, true, true, [(42, "2")].into_iter());
        assert_eq!(b.evaluate(&s), 1);
        for line in [
            "File;active;gt;NaN;value;1;1",
            "File;active;gt;0;value;0;1",
            "File;active;lt;3;value;1;1;2",
            "File;active;gt;2;bad;1;1",
        ] {
            assert!(b.configure(line).is_err());
            assert_eq!(b.incidents[0].state(0), "À traiter");
        }
        b.configure("File;active;gt;9;value;1;1").unwrap();
        assert_eq!(b.incidents[0].state(0), "Règle retirée ou modifiée");
    }
}
