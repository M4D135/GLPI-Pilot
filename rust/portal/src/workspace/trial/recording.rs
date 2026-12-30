//! Journal for the original assistant. The manual tools journal is independent.
//! A trial is resumable for capture only with its in-memory consent. Each durable
//! snapshot is closed, including the last one written before a crash.
use super::*;

const FILE: &str = "relais-assistant-essais.v1";
const GONE: &str = "Aucun journal d’essai ne correspond à cette demande.";
const STOP: &str = "Arrêtez d’abord l’enregistrement en cours.";
const NO_RUN: &str = "Aucun essai n’est en cours d’enregistrement.";
const ENDED: &str = "Cette réponse appartient à un essai terminé.";
const MISSING: &str = "Cette réponse n’appartient pas à l’essai en cours.";
const CHANGED: &str = "Journal modifié. Rechargez l’état avant de continuer.";
const VERDICT: &str = "Avis inconnu.";
const EXPECTED: &str = "Le ticket attendu s’écrit avec son numéro seul, par exemple 12345.";
const LIMIT_TIME: u64 = 12 * 3600;

#[derive(Clone, Debug)]
struct Consent {
    id: String,
    start: u64,
    revision: u64,
}
#[derive(Clone, Default)]
pub(crate) struct Recorder {
    active: Option<Consent>,
    notice: &'static str,
}

fn field<'a>(a: &'a Value, k: &str, n: usize) -> Result<&'a str> {
    match &a[k] {
        Value::Null => Ok(""),
        Value::String(s) if s.encode_utf16().count() <= n => Ok(s.trim()),
        _ => Err(BAD),
    }
}
fn timestamp(t: u64) -> Result<String> {
    Ok(
        chrono::DateTime::from_timestamp(i64::try_from(t).map_err(|_| BAD)?, 0)
            .ok_or(BAD)?
            .to_rfc3339(),
    )
}
impl Store {
    fn recordings(&self) -> Result<Journal> {
        let path = self.root.join(FILE);
        let saved = if path.try_exists().map_err(|_| IO)? {
            decode::<Journal>(&path)?
        } else {
            Journal {
                site: self.data.site.clone(),
                revision: 0,
                trials: vec![],
            }
        };
        saved.check(&self.data.site)?;
        if saved.trials.iter().any(|t| t.end.is_none()) {
            return Err(BAD);
        }
        Ok(saved)
    }
    // Store owns the site's exclusive lock. Recheck the current user, source
    // and lock generation again at atomic rename, not only on entry.
    pub(crate) fn recording<T>(
        &self,
        state: &mut Recorder,
        check: impl Fn() -> Result<()>,
        f: impl FnOnce(&mut Recorder, &mut Journal) -> Result<T>,
    ) -> Result<T> {
        check()?;
        let mut saved = self.recordings()?;
        if let Some(active) = &state.active
            && (active.revision != saved.revision
                || !saved
                    .trials
                    .last()
                    .is_some_and(|t| t.id == active.id && t.start == active.start))
        {
            *state = Recorder::default();
            return Err(CHANGED);
        }
        let mut next = state.clone();
        let before = saved.revision;
        let result = f(&mut next, &mut saved)?;
        if saved.revision != before {
            saved.check(&self.data.site)?;
            team::write_checked(&self.root.join(FILE), &sealed(&saved)?, true, check)?;
        } else {
            check()?
        }
        *state = next;
        Ok(result)
    }
}

impl Recorder {
    pub(crate) fn active_id(&self) -> Option<&str> {
        self.active.as_ref().map(|s| s.id.as_str())
    }
    pub(crate) fn expire(&mut self, now: u64) -> bool {
        if self
            .active
            .as_ref()
            .is_some_and(|s| now < s.start || now - s.start >= LIMIT_TIME)
        {
            self.active = None;
            self.notice = "Essai arrêté à l’expiration de la période d’enregistrement.";
            return true;
        }
        false
    }
    fn touch(&mut self, j: &mut Journal) -> Result<()> {
        j.revision = j.revision.checked_add(1).ok_or(BAD)?;
        if let Some(run) = &mut self.active {
            run.revision = j.revision;
        }
        Ok(())
    }
    fn last<'a>(&self, j: &'a Journal, a: &Value) -> Result<&'a Trial> {
        if self.active.is_some() {
            return Err(STOP);
        }
        let id = a["essai"]
            .as_str()
            .filter(|s| team::identifier(s))
            .ok_or(GONE)?;
        j.trials.iter().find(|t| t.id == id).ok_or(GONE)
    }
    pub(crate) fn status(&self, j: &Journal) -> Result<Value> {
        let trial = j.trials.last();
        let mut v = json!({"recording":false,"id":"","name":"","started":null,"questions":0,"judged":0,
            "last":trial.map(|t|json!({"id":t.id,"folder":"Journal local chiffré","page":"Bilan local"})),
            "notice":self.notice,"unavailable":false});
        if let Some(active) = &self.active {
            let t = trial.filter(|t| t.id == active.id).ok_or(CHANGED)?;
            let totals = t.totals();
            v = json!({"recording":true,"id":t.id,"name":t.name,"started":timestamp(t.start)?,
                "questions":t.entries.len(),"judged":totals["jugees"],"last":null,"notice":self.notice,"unavailable":false});
        }
        Ok(v)
    }
    pub(crate) fn start(&mut self, j: &mut Journal, a: &Value, now: u64) -> Result<Value> {
        if self.active.is_some() {
            return self.status(j);
        }
        let name = checked(field(a, "name", 80)?, 80)?;
        if name.chars().any(char::is_control) {
            return Err(BAD);
        }
        if j.trials.len() >= 50 {
            return Err(
                "Le journal contient déjà 50 essais. Supprimez un ancien essai avant de continuer.",
            );
        }
        let id = team::guid()?;
        j.trials.push(Trial {
            id: id.clone(),
            name,
            start: now,
            end: Some(now),
            entries: vec![],
        });
        self.active = Some(Consent {
            id,
            start: now,
            revision: j.revision,
        });
        self.notice = "";
        self.touch(j)?;
        self.status(j)
    }
    pub(crate) fn answered(
        &mut self,
        j: &mut Journal,
        id: &str,
        q: &str,
        elapsed: u64,
        answer: &Value,
        now: u64,
    ) -> Result<usize> {
        if self.expire(now) || self.active_id() != Some(id) {
            return Err(ENDED);
        }
        let question = checked(q, 2000)?;
        if question.is_empty() || question.chars().any(char::is_control) {
            return Err(BAD);
        }
        let trial = j.trials.last_mut().filter(|t| t.id == id).ok_or(CHANGED)?;
        if trial.entries.len() >= 300 {
            return Err(ENDED);
        }
        let mut shown = Vec::new();
        for row in ["sources", "points"]
            .iter()
            .filter_map(|k| answer[*k].as_array())
            .flatten()
        {
            if let Some(id) = row["ticket"]["id"]
                .as_str()
                .filter(|v| !v.is_empty() && v.len() <= 9 && v.bytes().all(|c| c.is_ascii_digit()))
                && !shown.iter().any(|key| key == id)
            {
                shown.push(id.to_owned());
            }
            if shown.len() == 20 {
                break;
            }
        }
        trial.entries.push(Entry {
            known: None,
            shown,
            question,
            rating: None,
            elapsed_ms: Some(elapsed),
        });
        trial.end = Some(now);
        let n = trial.entries.len();
        if n == 300 {
            self.active = None;
            self.notice = "Essai arrêté après 300 questions enregistrées.";
        }
        self.touch(j)?;
        Ok(n)
    }
    pub(crate) fn mark(
        &mut self,
        j: &mut Journal,
        a: &Value,
        now: u64,
        lookup: impl FnOnce(&str) -> Result<bool>,
    ) -> Result<Value> {
        if a.get("essai").is_some()
            && (self.active.is_none() || a["essai"].as_str() != self.active_id())
        {
            return Err(ENDED);
        }
        let id = self.active_id().ok_or(NO_RUN)?;
        let trial = j.trials.last_mut().filter(|t| t.id == id).ok_or(CHANGED)?;
        let n = a["number"]
            .as_u64()
            .filter(|n| (1..=300).contains(n))
            .ok_or(MISSING)? as usize;
        let entry = trial.entries.get_mut(n - 1).ok_or(MISSING)?;
        let verdict = a["verdict"].as_str().unwrap_or_default();
        if !matches!(verdict, "bonne" | "incomplete" | "fausse") {
            return Err(VERDICT);
        }
        let ticket = field(a, "expected", 24)?.trim_start_matches('#');
        if ticket.len() > 9 || !ticket.bytes().all(|c| c.is_ascii_digit()) {
            return Err(EXPECTED);
        }
        let rating = Rating::new(verdict, ticket, field(a, "comment", 500)?)?;
        let known = if ticket.is_empty() {
            None
        } else {
            Some(lookup(ticket)?)
        };
        entry.rating = Some(rating);
        entry.known = known;
        trial.end = Some(now);
        self.touch(j)?;
        Ok(json!({"number":n,"verdict":verdict,"known":known}))
    }
    pub(crate) fn stop(&mut self, j: &mut Journal, now: u64) -> Result<Value> {
        let id = self.active.take().ok_or(NO_RUN)?.id;
        j.trials
            .last_mut()
            .filter(|t| t.id == id)
            .ok_or(CHANGED)?
            .end = Some(now);
        self.touch(j)?;
        self.review(j, &json!({"essai":id}))
    }
    pub(crate) fn review(&self, j: &Journal, a: &Value) -> Result<Value> {
        let t = self.last(j, a)?;
        let mut report = t.public();
        let mut times = t
            .entries
            .iter()
            .filter_map(|e| e.elapsed_ms)
            .collect::<Vec<_>>();
        times.sort_unstable();
        let n = times.len();
        let median = if n == 0 {
            0.
        } else {
            (times[n / 2] as f64 + times[(n - 1) / 2] as f64) / 2000.
        };
        let mut findings = Vec::new();
        for (i, row) in t.entries.iter().enumerate() {
            let Some(rating) = &row.rating else { continue };
            if rating.verdict == "bonne" {
                continue;
            }
            let place = if row.known == Some(false) {
                "bibliotheque"
            } else if !rating.ticket.is_empty() && row.shown.contains(&rating.ticket) {
                "reponse"
            } else {
                ""
            };
            // A missing citation alone says nothing about internal retrieval.
            let detail = if place.is_empty() {
                let label = if rating.ticket.is_empty() {
                    "Réponse à vérifier selon l’avis donné"
                } else {
                    "Ticket attendu absent des citations"
                };
                vec![json!({"label":label})]
            } else {
                vec![]
            };
            findings.push(json!({"number":i+1,"place":place,"findings":detail}));
        }
        report["constats"] = json!(findings);
        report["perimetre"] = json!(
            "Avis de l’opérateur et tickets cités, sans diagnostic des étapes internes du modèle."
        );
        let totals = &mut report["totaux"];
        totals["dureeMedianeS"] = json!(median);
        totals["attentions"] = json!(findings.len());
        // Missing trace checks are deliberately not counted as successful checks.
        totals["erreurs"] = Value::Null;
        let summary = format!(
            "{} questions • {} jugées • {} bonnes • {} incomplètes • {} fausses",
            n, totals["jugees"], totals["bonnes"], totals["incompletes"], totals["fausses"]
        );
        let text = serde_json::to_string_pretty(&report).map_err(|_| BAD)?;
        Ok(
            json!({"recording":false,"id":t.id,"folder":"Journal local chiffré","page":"Questions et avis conservés dans le journal chiffré du poste",
            "report":text,"markdown":summary,"totals":report["totaux"],"findings":findings}),
        )
    }
    pub(crate) fn replay(&self, j: &Journal, a: &Value) -> Result<Value> {
        self.last(j, a)?.questions()
    }
    pub(crate) fn delete(&mut self, j: &mut Journal, a: &Value) -> Result<Value> {
        let id = self.last(j, a)?.id.clone();
        j.trials.retain(|t| t.id != id);
        self.notice = "";
        self.touch(j)?;
        self.status(j)
    }
}

#[cfg(test)]
mod tests;
