//! Manual evaluation journal (`relais.journal.*`) for the original WebView.
//! Strict C# parity with `PilotApplication.RelaisJournal.cs`:
//! - Never records requester (`Role::User`) conversations or runs in demo/locked mode.
//! - Rejects invalid verdicts, malformed expected ticket numbers, and exports while recording.
//! - Exported reports contain aggregate counters/verdicts only (`textesInclus: false`).
use super::*;
use crate::site::Site;
use std::collections::BTreeMap;

pub(super) const OPS: &[&str] = &[
    "relais.journal.status",
    "relais.journal.start",
    "relais.journal.mark",
    "relais.journal.stop",
    "relais.journal.review",
    "relais.journal.save",
    "relais.journal.replay",
    "relais.journal.delete",
];

const ERR_UNAVAILABLE: &str =
    "Fermez la simulation et déverrouillez le poste pour enregistrer un journal d’essai.";
const ERR_STOP_FIRST: &str = "Arrêtez d’abord l’enregistrement en cours.";
const ERR_NONE_RECORDING: &str = "Aucun essai n’est en cours d’enregistrement.";
const ERR_NO_TRIAL: &str = "Aucun journal d’essai ne correspond à cette demande.";
const ERR_BAD_VERDICT: &str = "Avis inconnu.";
const ERR_BAD_EXPECTED: &str = "Le ticket attendu s’écrit avec son numéro seul, par exemple 12345.";
const ERR_BAD_NUMBER: &str = "Numéro de question invalide.";
const ERR_BAD_TEXT: &str = "Saisie invalide ou trop longue.";

#[derive(Clone, Debug)]
struct MarkEntry {
    verdict: String,
    expected: String,
    // Do not retain free-text comments in this counters-only journal.
}

#[derive(Clone, Debug)]
struct JournalRun {
    id: String,
    name: String,
    site: String,
    started: String,
    stopped: Option<String>,
    marks: BTreeMap<u64, MarkEntry>,
}

impl JournalRun {
    fn totals(&self) -> Value {
        let count = |v: &str| self.marks.values().filter(|m| m.verdict == v).count();
        let good = count("bonne");
        let half = count("incomplete");
        let bad = count("fausse");
        json!({
            "questions": self.marks.len(),
            "jugees": good + half + bad,
            "bonnes": good,
            "incompletes": half,
            "fausses": bad,
            "textesInclus": false,
            "complet": self.stopped.is_some()
        })
    }

    fn report_json(&self) -> Value {
        let rows: Vec<Value> = self
            .marks
            .iter()
            .map(|(n, m)| {
                json!({
                    "n": n,
                    "avis": m.verdict,
                    "attendu": if m.expected.is_empty() { Value::Null } else { json!(m.expected) }
                })
            })
            .collect();
        json!({
            "format": "glpi-pilot-compteurs/1",
            "textesInclus": false,
            "totaux": self.totals(),
            "questions": rows
        })
    }

    fn markdown(&self) -> String {
        let t = self.totals();
        format!(
            "## Journal d’essai ({})\n- Questions évaluées : {}\n- Bonnes : {} · Incomplètes : {} · Fausses : {}\n- Textes privés inclus : non\n",
            self.id, t["jugees"], t["bonnes"], t["incompletes"], t["fausses"]
        )
    }

    fn replay_questions(&self) -> Value {
        let rows: Vec<Value> = self
            .marks
            .iter()
            .take(200)
            .map(|(n, m)| {
                let mut item = json!({
                    "id": format!("j{:03}", n),
                    "categorie": "journal",
                    "confidentiel": true,
                    "question": Value::Null
                });
                if !m.expected.is_empty() {
                    item["attendu"] = json!({ "ticketsCites": [m.expected] });
                }
                item
            })
            .collect();
        json!({
            "format": "glpi-aipilot-banc-questions/1",
            "name": "Journal d’essai",
            "count": rows.len(),
            "questions": rows
        })
    }
}

#[derive(Default)]
pub(super) struct State {
    active: Option<JournalRun>,
    history: Vec<JournalRun>,
}

impl State {
    pub(super) fn view(&self) -> Value {
        let trials: Vec<Value> = self
            .history
            .iter()
            .rev()
            .map(|r| {
                json!({
                    "id": r.id,
                    "name": r.name,
                    "started": r.started,
                    "stopped": r.stopped,
                    "totals": r.totals()
                })
            })
            .collect();
        match &self.active {
            Some(run) => json!({
                "recording": true,
                "unavailable": false,
                "id": run.id,
                "name": run.name,
                "started": run.started,
                "marked": run.marks.len(),
                "trials": trials
            }),
            None => json!({
                "recording": false,
                "unavailable": false,
                "id": "",
                "name": "",
                "trials": trials
            }),
        }
    }

    pub(super) fn start(&mut self, site: &str, name: &str) -> Local<Value> {
        if self.active.is_some() {
            return Ok(self.view());
        }
        let clean_name = name.trim();
        if clean_name.encode_utf16().count() > 80 || clean_name.chars().any(char::is_control) {
            return Err(ERR_BAD_TEXT);
        }
        let id = format!("essai-{}", &team::guid()?[..8]);
        self.active = Some(JournalRun {
            id,
            name: clean_name.to_owned(),
            site: site.to_owned(),
            started: team::stamp(),
            stopped: None,
            marks: BTreeMap::new(),
        });
        Ok(self.view())
    }

    pub(super) fn mark(&mut self, a: &Value) -> Local<Value> {
        let run = self.active.as_mut().ok_or(ERR_NONE_RECORDING)?;
        if let Some(trial) = a.get("essai").and_then(Value::as_str)
            && !trial.is_empty()
            && trial != run.id
        {
            return Err(ERR_NO_TRIAL);
        }
        let number = a["number"]
            .as_u64()
            .filter(|n| *n >= 1 && *n <= 300)
            .ok_or(ERR_BAD_NUMBER)?;
        let verdict = a["verdict"].as_str().unwrap_or("");
        if !matches!(verdict, "bonne" | "incomplete" | "fausse") {
            return Err(ERR_BAD_VERDICT);
        }
        let raw_expected = a["expected"].as_str().unwrap_or("").trim();
        let expected = raw_expected.trim_start_matches('#');
        if !expected.is_empty()
            && (expected.len() > 9 || !expected.bytes().all(|b| b.is_ascii_digit()))
        {
            return Err(ERR_BAD_EXPECTED);
        }
        let comment = a["comment"].as_str().unwrap_or("").trim();
        if comment.encode_utf16().count() > 500
            || comment
                .chars()
                .any(|c| c.is_control() && !matches!(c, '\n' | '\t'))
        {
            return Err(ERR_BAD_TEXT);
        }
        run.marks.insert(
            number,
            MarkEntry {
                verdict: verdict.to_owned(),
                expected: expected.to_owned(),
            },
        );
        Ok(json!({
            "number": number,
            "verdict": verdict,
            "known": Value::Null
        }))
    }

    pub(super) fn stop(&mut self) -> Local<Value> {
        let mut run = self.active.take().ok_or(ERR_NONE_RECORDING)?;
        run.stopped = Some(team::stamp());
        let review = self.review_run(&run)?;
        self.history.push(run);
        if self.history.len() > 20 {
            self.history.remove(0);
        }
        Ok(review)
    }

    fn require_stopped(&self, a: &Value) -> Local<&JournalRun> {
        if self.active.is_some() {
            return Err(ERR_STOP_FIRST);
        }
        let wanted = a["essai"].as_str().unwrap_or("").trim();
        if wanted.is_empty() {
            return self.history.last().ok_or(ERR_NO_TRIAL);
        }
        self.history
            .iter()
            .rev()
            .find(|r| r.id == wanted)
            .ok_or(ERR_NO_TRIAL)
    }

    fn review_run(&self, run: &JournalRun) -> Local<Value> {
        let report = run.report_json();
        let text = serde_json::to_string_pretty(&report).map_err(|_| team::IO)?;
        Ok(json!({
            "recording": false,
            "id": run.id,
            "site": run.site,
            "report": text,
            "markdown": run.markdown(),
            "totals": report["totaux"],
            "findings": []
        }))
    }

    pub(super) fn review(&self, a: &Value) -> Local<Value> {
        let run = self.require_stopped(a)?;
        self.review_run(run)
    }

    pub(super) fn report_bytes(&self, a: &Value) -> Local<Vec<u8>> {
        let run = self.require_stopped(a)?;
        let report = run.report_json();
        let mut text = serde_json::to_string_pretty(&report).map_err(|_| team::IO)?;
        text.push('\n');
        Ok(text.into_bytes())
    }

    pub(super) fn replay(&self, a: &Value) -> Local<Value> {
        let run = self.require_stopped(a)?;
        Ok(run.replay_questions())
    }

    pub(super) fn delete(&mut self, a: &Value) -> Local<Value> {
        if self.active.is_some() {
            return Err(ERR_STOP_FIRST);
        }
        let wanted = a["essai"].as_str().unwrap_or("").trim();
        let pos = if wanted.is_empty() {
            self.history.len().checked_sub(1)
        } else {
            self.history.iter().rposition(|r| r.id == wanted)
        }
        .ok_or(ERR_NO_TRIAL)?;
        self.history.remove(pos);
        Ok(self.view())
    }
}

impl Host {
    pub(super) fn journal_action(&mut self, win: &Window, op: &str, a: &Value) -> Local<Value> {
        let role = self.profile.active();
        let blocked = role == Role::User || policy::blocked() || self.demo.is_some();
        if op == "relais.journal.status" {
            if blocked {
                return Ok(json!({ "recording": false, "unavailable": true }));
            }
            return Ok(self.journal.view());
        }
        if role == Role::User {
            return Err(PROFILE);
        }
        if policy::blocked() || self.demo.is_some() {
            return Err(ERR_UNAVAILABLE);
        }
        match op {
            "relais.journal.start" => {
                let site = if self.check {
                    "https://simulation.glpi-pilot.invalid/".to_owned()
                } else {
                    Site::parse(&archives::site(&self.settings.value)?)
                        .map(|s| s.home().to_owned())
                        .unwrap_or_default()
                };
                self.journal.start(&site, a["name"].as_str().unwrap_or(""))
            }
            "relais.journal.mark" => self.journal.mark(a),
            "relais.journal.stop" => self.journal.stop(),
            "relais.journal.review" => self.journal.review(a),
            "relais.journal.save" => {
                let bytes = self.journal.report_bytes(a)?;
                if self.check {
                    return Ok(
                        json!({ "cancelled": true, "path": "", "preparedBytes": bytes.len() }),
                    );
                }
                let path = match files::dialog(
                    win,
                    Some("json"),
                    "rapport-essai.json",
                    "Rapport de l’essai (*.json)\0*.json\0",
                ) {
                    Ok(p) => p,
                    Err("Choix annulé.") => return Ok(json!({ "cancelled": true, "path": "" })),
                    Err(e) => return Err(e),
                };
                let file = path.to_str().ok_or(team::IO)?;
                let target = metrics::file_path(file, "json")?;
                if !win.confirm(&format!(
                    "Enregistrer les compteurs de l’essai (sans texte libre) ?\n{file}"
                )) {
                    return Ok(json!({ "cancelled": true, "path": "" }));
                }
                team::write_checked(target, &bytes, false, || {
                    if policy::blocked() || policy::profile() != self.profile {
                        Err(PROFILE)
                    } else {
                        Ok(())
                    }
                })?;
                Ok(json!({ "cancelled": false, "path": file }))
            }
            "relais.journal.replay" => self.journal.replay(a),
            "relais.journal.delete" => self.journal.delete(a),
            _ => Err(UNAVAILABLE),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn journal_lifecycle_enforces_validation_and_redacts_private_comments() {
        let mut s = State::default();
        assert_eq!(s.view()["recording"], false);

        let started = s
            .start("https://fictif.glpi-pilot.invalid/", "Essai A")
            .unwrap();
        assert_eq!(started["recording"], true);
        let trial_id = started["id"].as_str().unwrap().to_owned();

        // Invalid verdict & expected ticket rejected
        assert_eq!(
            s.mark(&json!({"number": 1, "verdict": "inconnu"}))
                .unwrap_err(),
            ERR_BAD_VERDICT
        );
        assert_eq!(
            s.mark(&json!({"number": 1, "verdict": "bonne", "expected": "ABC"}))
                .unwrap_err(),
            ERR_BAD_EXPECTED
        );
        // Operations requiring stopped journal refused while active
        assert_eq!(
            s.review(&json!({"essai": trial_id})).unwrap_err(),
            ERR_STOP_FIRST
        );
        assert_eq!(
            s.delete(&json!({"essai": trial_id})).unwrap_err(),
            ERR_STOP_FIRST
        );

        // Valid marks with private comment
        s.mark(&json!({
            "essai": trial_id,
            "number": 1,
            "verdict": "bonne",
            "expected": "#42001",
            "comment": "Texte privé confidentiel à ne jamais exporter"
        }))
        .unwrap();
        s.mark(&json!({
            "essai": trial_id,
            "number": 2,
            "verdict": "fausse",
            "expected": "42002"
        }))
        .unwrap();

        let stopped = s.stop().unwrap();
        assert_eq!(stopped["recording"], false);
        assert_eq!(stopped["totals"]["jugees"], 2);
        assert_eq!(stopped["totals"]["bonnes"], 1);
        assert_eq!(stopped["totals"]["fausses"], 1);
        assert_eq!(stopped["totals"]["textesInclus"], false);

        // Export bytes never contain private comment text
        let raw = String::from_utf8(s.report_bytes(&json!({"essai": trial_id})).unwrap()).unwrap();
        assert!(!raw.contains("confidentiel"));
        assert!(raw.contains("\"textesInclus\": false"));

        // Replay produces confidential bench questions with expected citations
        let replay = s.replay(&json!({"essai": trial_id})).unwrap();
        assert_eq!(replay["count"], 2);
        assert_eq!(
            replay["questions"][0]["attendu"]["ticketsCites"][0],
            "42001"
        );

        // Delete removes the trial
        let after = s.delete(&json!({"essai": trial_id})).unwrap();
        assert_eq!(after["trials"].as_array().unwrap().len(), 0);
        assert_eq!(
            s.review(&json!({"essai": trial_id})).unwrap_err(),
            ERR_NO_TRIAL
        );
    }
}
