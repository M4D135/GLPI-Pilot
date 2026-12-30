//! In-memory simulation wiring for the 6 `study.*` and local `trial.*` operations against Demo.
//! Preserves manual learning (at-rest disabled by default, cards require explicit review),
//! profile isolation (no personal notes or disk state), and never invents answers or exams.
use super::{BAD, Demo, Local, team};
use glpi_pilot::context::plain;
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "study.view",
    "study.start",
    "study.stop",
    "study.idle",
    "study.review",
    "study.feedback",
    "trial.state",
    "trial.start",
    "trial.pause",
    "trial.finish",
    "trial.resume",
    "trial.item",
    "trial.grade",
    "trial.report",
    "trial.copy",
    "trial.save",
    "trial.erase",
];

const MAX_WAITING_CARDS: usize = 20;
const MIN_RESOLVED_TICKETS: usize = 2;
const SHORT_TRIAL_MAX: usize = 6;
const FULL_TRIAL_MAX: usize = 20;
const CARD_PREFIX: &str = "savoir:";

const ERR_NO_SUBJECT: &str = "Aucun sujet à étudier pour le moment. Donnez un sujet, ou relisez d’abord les fiches en attente.";
const ERR_CARD_MISSING: &str = "Cette fiche n’existe plus. Actualisez la page.";
const ERR_BAD_LINE: &str = "Ligne de fiche invalide.";
const ERR_BAD_VERDICT: &str = "Relecture inconnue.";
const ERR_EMPTY_CARD: &str = "Une fiche corrigée doit conserver au moins un élément.";
const ERR_NOT_CARD: &str = "Cette source n’est pas une fiche du service.";
const ERR_TRIAL_RUNNING: &str = "Une épreuve est déjà en cours.";
const ERR_TRIAL_LENGTH: &str = "Longueur d’épreuve inconnue.";
const ERR_NO_TRIAL: &str = "Aucune épreuve à terminer.";
const ERR_NO_RESOLVED: &str =
    "Aucun ticket résolu avec solution n’est disponible dans le relevé de simulation.";
const TRIAL_SIM_NOTE: &str = "Simulation locale sans moteur IA actif : questions préparées sur les tickets résolus fictifs, aucune réponse inventée.";

#[derive(Default)]
pub(super) struct State {
    at_rest_allowed: bool,
    working: bool,
    asked: bool,
    last_subject: String,
    last_stage: &'static str,
    last_done: usize,
    last_total: usize,
    topics: Vec<Topic>,
    cards: Vec<CardRow>,
    refutations: Vec<Refutation>,
    trial: Option<TrialRun>,
    shown: Option<(u64, String)>,
}

#[derive(Clone)]
struct Topic {
    id: String,
    subject: String,
    reason: String,
    at: String,
    stage: &'static str,
    outcome: &'static str,
    refused: bool,
}

#[derive(Clone)]
struct CardLine {
    text: String,
    edited: bool,
    tickets: Vec<String>,
}

#[derive(Clone)]
struct CardBody {
    subject: String,
    tickets: usize,
    signs: Vec<CardLine>,
    causes: Vec<CardLine>,
    gestures: Vec<CardLine>,
    controls: Vec<CardLine>,
}

#[derive(Clone)]
struct CardRow {
    id: String,
    topic_id: String,
    status: &'static str,
    reason: &'static str,
    at: String,
    reviewed: bool,
    card: CardBody,
}

#[derive(Clone)]
struct Refutation {
    card_id: String,
    conversation_id: String,
    receipt: String,
}

#[derive(Clone)]
struct TrialItem {
    id: String,
    ticket: String,
}

#[derive(Clone)]
struct TrialRun {
    length: &'static str,
    started: String,
    running: bool,
    over: bool,
    note: &'static str,
    items: Vec<TrialItem>,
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

fn req_bool(a: &Value, key: &str) -> Local<bool> {
    a.get(key).and_then(Value::as_bool).ok_or(BAD)
}

fn opt_bool(a: &Value, key: &str, default: bool) -> Local<bool> {
    match a.get(key) {
        None | Some(Value::Null) => Ok(default),
        Some(Value::Bool(b)) => Ok(*b),
        _ => Err(BAD),
    }
}

fn read_lines(a: &Value, key: &str) -> Local<Vec<String>> {
    let Some(v) = a.get(key) else {
        return Ok(Vec::new());
    };
    if v.is_null() {
        return Ok(Vec::new());
    }
    let arr = v.as_array().ok_or(ERR_BAD_LINE)?;
    let mut out = Vec::new();
    for item in arr.iter().take(20) {
        let s = item.as_str().ok_or(ERR_BAD_LINE)?;
        if s.encode_utf16().count() > 500 || s.contains('\0') {
            return Err(ERR_BAD_LINE);
        }
        let trimmed = s.trim();
        if !trimmed.is_empty() {
            out.push(trimmed.to_owned());
        }
    }
    Ok(out)
}

fn merge_corrected_lines(existing: &[CardLine], edited: Vec<String>) -> Vec<CardLine> {
    edited
        .into_iter()
        .map(|text| {
            if let Some(prev) = existing.iter().find(|l| l.text == text) {
                prev.clone()
            } else {
                CardLine {
                    text,
                    edited: true,
                    tickets: Vec::new(),
                }
            }
        })
        .collect()
}

fn line_json(l: &CardLine) -> Value {
    json!({
        "text": l.text,
        "edited": l.edited,
        "tickets": l.tickets
    })
}

fn card_row_json(row: &CardRow) -> Value {
    json!({
        "id": row.id,
        "status": row.status,
        "reason": row.reason,
        "at": row.at,
        "reviewed": row.reviewed,
        "card": {
            "subject": row.card.subject,
            "tickets": row.card.tickets,
            "signs": row.card.signs.iter().map(line_json).collect::<Vec<_>>(),
            "causes": row.card.causes.iter().map(line_json).collect::<Vec<_>>(),
            "gestures": row.card.gestures.iter().map(line_json).collect::<Vec<_>>(),
            "controls": row.card.controls.iter().map(line_json).collect::<Vec<_>>()
        }
    })
}

fn is_resolved_with_solution(r: &[String]) -> bool {
    matches!(r[2].as_str(), "Résolu" | "Clos") && !r[22].trim().is_empty()
}

fn clip_title(raw: &str) -> String {
    let mut parts = raw.split(" · ");
    match (parts.next(), parts.next(), parts.next(), parts.next()) {
        (Some(_site), Some(title), Some(marker), None)
            if !title.is_empty() && marker.starts_with("cas fictif ") =>
        {
            title.to_owned()
        }
        _ => raw.chars().take(180).collect(),
    }
}

impl Demo {
    pub(in crate::ui::original) fn apprentissage(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        if matches!(
            op,
            "trial.start" | "trial.erase" | "trial.finish" | "trial.pause" | "trial.resume"
        ) {
            self.apprentissage.shown = None;
        }
        match op {
            "study.view" => Ok(self.study_view()),
            "study.start" => self.study_start(a),
            "study.stop" => Ok(self.study_stop()),
            "study.idle" => self.study_idle(a),
            "study.review" => self.study_review(a),
            "study.feedback" => self.study_feedback(a),
            "trial.state" => Ok(self.trial_view()),
            "trial.start" => self.trial_start(a),
            "trial.pause" => Ok(self.trial_pause()),
            "trial.finish" => self.trial_finish(),
            "trial.erase" => {
                self.apprentissage.trial = None;
                Ok(self.trial_view())
            }
            "trial.resume" => {
                let run = self
                    .apprentissage
                    .trial
                    .as_mut()
                    .filter(|r| !r.over)
                    .ok_or("Aucune épreuve à reprendre.")?;
                if run.running {
                    return Err(ERR_TRIAL_RUNNING);
                }
                run.running = true;
                Ok(self.trial_view())
            }
            "trial.grade" => {
                let verdict = opt_text(a, "verdict", 16)?;
                if !matches!(verdict, "" | "bonne" | "incomplete" | "fausse") {
                    return Err("Note inconnue.");
                }
                let item_id = opt_text(a, "id", 40)?;
                let run = self
                    .apprentissage
                    .trial
                    .as_ref()
                    .ok_or("Question inconnue dans cette épreuve.")?;
                if !run.items.iter().any(|it| it.id == item_id) {
                    return Err("Question inconnue dans cette épreuve.");
                }
                Err("Cette question n’a pas encore été posée.")
            }
            "trial.item" => {
                let item = self
                    .apprentissage
                    .trial
                    .as_ref()
                    .and_then(|run| run.items.iter().find(|it| a["id"] == it.id))
                    .ok_or("Question inconnue dans cette épreuve.")?;
                let row = self
                    .table
                    .rows()
                    .iter()
                    .find(|r| r[0] == item.ticket)
                    .ok_or(BAD)?;
                Ok(
                    json!({"id":item.id,"ticket":item.ticket,"kind":"examen","messages":[plain(&row[18])],"title":row[1],"expected":plain(&row[22]),"precedents":[],"hidden":0,"asked":false,"verdict":"","cause":"","place":"","computed":"","corrected":false,"seen":[]}),
                )
            }
            "trial.copy" | "trial.save" => {
                let (_, text) = self
                    .apprentissage
                    .shown
                    .as_ref()
                    .filter(|(r, _)| *r == rev)
                    .ok_or("Affichez le rapport avant de le transmettre.")?;
                Ok(json!({"text":text}))
            }
            "trial.report" => {
                let run = self
                    .apprentissage
                    .trial
                    .as_ref()
                    .ok_or("Aucune épreuve : lancez-en une pour avoir un rapport.")?;
                // Only an allow-list of aggregate fields may leave the private screen.
                let summary = json!({"simulation":true,"length":run.length,"prepared":run.items.len(),"graded":0,"over":run.over});
                let text = serde_json::to_string_pretty(&summary).map_err(|_| BAD)?;
                self.apprentissage.shown = Some((rev, text.clone()));
                Ok(
                    json!({"text":text,"lines":[format!("{} questions préparées avec le relevé de simulation.",run.items.len()),"Aucune réponse du moteur évaluée."],"against":[],"over":run.over}),
                )
            }
            _ => Err(BAD),
        }
    }

    fn candidate_subjects(&self) -> Vec<(String, usize)> {
        let mut counts: BTreeMap<String, usize> = BTreeMap::new();
        for r in self.table.rows() {
            if is_resolved_with_solution(r) && !r[8].trim().is_empty() {
                *counts.entry(r[8].trim().to_owned()).or_default() += 1;
            }
        }
        let mut list: Vec<(String, usize)> = counts
            .into_iter()
            .filter(|(_, n)| *n >= MIN_RESOLVED_TICKETS)
            .collect();
        list.sort_by(|a, b| b.1.cmp(&a.1).then_with(|| a.0.cmp(&b.0)));
        list
    }

    fn next_subject(&self) -> Option<(String, String)> {
        let seen: BTreeSet<String> = self
            .apprentissage
            .topics
            .iter()
            .map(|t| plain(&t.subject))
            .collect();
        self.candidate_subjects()
            .into_iter()
            .find(|(subject, _)| !seen.contains(&plain(subject)))
            .map(|(subject, count)| {
                (
                    subject,
                    format!("{count} tickets résolus dans le relevé de simulation"),
                )
            })
    }

    fn study_view(&self) -> Value {
        let st = &self.apprentissage;
        let proposed_count = st.cards.iter().filter(|c| c.status == "proposed").count();
        let full = proposed_count >= MAX_WAITING_CARDS;
        let next = if full {
            None
        } else {
            self.next_subject().map(
                |(subject, reason)| json!({ "subject": subject, "reason": reason, "begun": false }),
            )
        };

        let cards: Vec<Value> = st
            .cards
            .iter()
            .filter(|c| c.status == "proposed")
            .map(|c| {
                let reason = st
                    .topics
                    .iter()
                    .find(|t| t.id == c.topic_id)
                    .map_or("", |t| t.reason.as_str());
                json!({
                    "card": card_row_json(c),
                    "reason": reason,
                    "exam": Value::Null
                })
            })
            .collect();

        let topics: Vec<Value> = st
            .topics
            .iter()
            .map(|t| {
                let card = st
                    .cards
                    .iter()
                    .find(|c| c.topic_id == t.id && c.status == "kept")
                    .or_else(|| st.cards.iter().find(|c| c.topic_id == t.id))
                    .map(card_row_json);
                json!({
                    "id": t.id,
                    "subject": t.subject,
                    "reason": t.reason,
                    "at": t.at,
                    "stage": t.stage,
                    "outcome": t.outcome,
                    "refused": t.refused,
                    "exam": Value::Null,
                    "card": card
                })
            })
            .collect();

        json!({
            "available": true,
            "tickets": "simulation:ticket:",
            "now": {
                "working": st.working,
                "failed": false,
                "asked": st.asked,
                "waits": "",
                "subject": st.last_subject,
                "stage": st.last_stage,
                "done": st.last_done,
                "total": st.last_total
            },
            "atRest": {
                "allowed": st.at_rest_allowed,
                "waits": if st.at_rest_allowed { "asleep" } else { "" }
            },
            "cards": cards,
            "next": next,
            "full": full,
            "topics": topics,
            "last": Value::Null
        })
    }

    fn study_start(&mut self, a: &Value) -> Local<Value> {
        let given = opt_text(a, "subject", 120)?;
        let (subject, reason) = if !given.is_empty() {
            (given.to_owned(), "Demandé manuellement".to_owned())
        } else {
            let proposed_count = self
                .apprentissage
                .cards
                .iter()
                .filter(|c| c.status == "proposed")
                .count();
            if proposed_count >= MAX_WAITING_CARDS {
                return Err(ERR_NO_SUBJECT);
            }
            self.next_subject().ok_or(ERR_NO_SUBJECT)?
        };

        let needle = plain(&subject);
        let matched: Vec<usize> = self
            .table
            .rows()
            .iter()
            .enumerate()
            .filter(|(_, r)| {
                is_resolved_with_solution(r)
                    && (plain(&r[8]).contains(&needle)
                        || plain(&r[1]).contains(&needle)
                        || plain(&r[18]).contains(&needle)
                        || plain(&r[22]).contains(&needle))
            })
            .map(|(i, _)| i)
            .collect();

        let stamp = team::stamp();
        let topic_id = team::guid()?;

        // Replace any older proposed/kept card on the same subject rather than duplicating.
        for card in &mut self.apprentissage.cards {
            if plain(&card.card.subject) == needle && matches!(card.status, "proposed" | "kept") {
                card.status = "withdrawn";
                card.reason = "replaced";
            }
        }
        // Clear any prior refusal when explicitly requested manually.
        for t in &mut self.apprentissage.topics {
            if plain(&t.subject) == needle {
                t.refused = false;
            }
        }

        if matched.len() < MIN_RESOLVED_TICKETS {
            self.apprentissage.topics.insert(
                0,
                Topic {
                    id: topic_id,
                    subject: subject.clone(),
                    reason,
                    at: stamp,
                    stage: "done",
                    outcome: "few",
                    refused: false,
                },
            );
            self.apprentissage.working = false;
            self.apprentissage.asked = true;
            self.apprentissage.last_subject = subject.clone();
            self.apprentissage.last_stage = "finished";
            self.apprentissage.last_done = matched.len();
            self.apprentissage.last_total = matched.len();
            return Ok(json!({ "started": true, "subject": subject }));
        }

        let mut signs_map: BTreeMap<String, Vec<String>> = BTreeMap::new();
        let mut causes_map: BTreeMap<String, Vec<String>> = BTreeMap::new();
        let mut gestures_map: BTreeMap<String, Vec<String>> = BTreeMap::new();

        for &idx in &matched {
            let r = &self.table.rows()[idx];
            let id = r[0].clone();
            let sign = clip_title(&r[1]);
            if !sign.is_empty() {
                signs_map.entry(sign).or_default().push(id.clone());
            }
            if !r[8].trim().is_empty() {
                let cause = format!("Catégorie « {} » ({})", r[8].trim(), r[19].trim());
                causes_map.entry(cause).or_default().push(id.clone());
            }
            let sol = r[22].trim().to_owned();
            if !sol.is_empty() {
                gestures_map.entry(sol).or_default().push(id);
            }
        }

        let to_lines = |map: BTreeMap<String, Vec<String>>| -> Vec<CardLine> {
            let mut items: Vec<CardLine> = map
                .into_iter()
                .map(|(text, tickets)| CardLine {
                    text,
                    edited: false,
                    tickets,
                })
                .collect();
            items.sort_by(|a, b| {
                b.tickets
                    .len()
                    .cmp(&a.tickets.len())
                    .then_with(|| a.text.cmp(&b.text))
            });
            items.truncate(8);
            items
        };

        let card_id = team::guid()?;
        let body = CardBody {
            subject: subject.clone(),
            tickets: matched.len(),
            signs: to_lines(signs_map),
            causes: to_lines(causes_map),
            gestures: to_lines(gestures_map),
            controls: Vec::new(),
        };

        self.apprentissage.topics.insert(
            0,
            Topic {
                id: topic_id.clone(),
                subject: subject.clone(),
                reason,
                at: stamp.clone(),
                stage: "done",
                outcome: "card",
                refused: false,
            },
        );
        self.apprentissage.cards.insert(
            0,
            CardRow {
                id: card_id,
                topic_id,
                status: "proposed",
                reason: "",
                at: stamp,
                reviewed: false,
                card: body,
            },
        );
        self.apprentissage.working = false;
        self.apprentissage.asked = true;
        self.apprentissage.last_subject = subject.clone();
        self.apprentissage.last_stage = "finished";
        self.apprentissage.last_done = matched.len();
        self.apprentissage.last_total = matched.len();

        Ok(json!({ "started": true, "subject": subject }))
    }

    fn study_stop(&mut self) -> Value {
        let was_working = self.apprentissage.working;
        self.apprentissage.working = false;
        json!({ "stopped": was_working })
    }

    fn study_idle(&mut self, a: &Value) -> Local<Value> {
        let enabled = req_bool(a, "enabled")?;
        self.apprentissage.at_rest_allowed = enabled;
        Ok(self.study_view())
    }

    fn study_review(&mut self, a: &Value) -> Local<Value> {
        let id = opt_text(a, "id", 64)?;
        let verdict = opt_text(a, "verdict", 16)?;
        let pos = self
            .apprentissage
            .cards
            .iter()
            .position(|c| c.id == id)
            .ok_or(ERR_CARD_MISSING)?;

        match verdict {
            "exact" => {
                let c = &mut self.apprentissage.cards[pos];
                c.status = "kept";
                c.reason = "";
                c.reviewed = true;
            }
            "corrected" => {
                let signs = read_lines(a, "signs")?;
                let causes = read_lines(a, "causes")?;
                let gestures = read_lines(a, "gestures")?;
                let controls = read_lines(a, "controls")?;
                if signs.is_empty()
                    && causes.is_empty()
                    && gestures.is_empty()
                    && controls.is_empty()
                {
                    return Err(ERR_EMPTY_CARD);
                }
                let c = &mut self.apprentissage.cards[pos];
                c.card.signs = merge_corrected_lines(&c.card.signs, signs);
                c.card.causes = merge_corrected_lines(&c.card.causes, causes);
                c.card.gestures = merge_corrected_lines(&c.card.gestures, gestures);
                c.card.controls = merge_corrected_lines(&c.card.controls, controls);
                c.status = "kept";
                c.reason = "";
                c.reviewed = true;
            }
            "wrong" => {
                let c = &mut self.apprentissage.cards[pos];
                c.status = "wrong";
                c.reason = "";
                c.reviewed = true;
            }
            "never" => {
                let topic_id = self.apprentissage.cards[pos].topic_id.clone();
                let c = &mut self.apprentissage.cards[pos];
                c.status = "withdrawn";
                c.reason = "refused";
                c.reviewed = true;
                if let Some(t) = self
                    .apprentissage
                    .topics
                    .iter_mut()
                    .find(|t| t.id == topic_id)
                {
                    t.refused = true;
                }
            }
            _ => return Err(ERR_BAD_VERDICT),
        }

        Ok(self.study_view())
    }

    fn study_feedback(&mut self, a: &Value) -> Local<Value> {
        let key = opt_text(a, "key", 100)?;
        let Some(card_id) = key.strip_prefix(CARD_PREFIX) else {
            return Err(ERR_NOT_CARD);
        };
        if card_id.is_empty() {
            return Err(ERR_NOT_CARD);
        }
        let conversation_id = opt_text(a, "conversationId", 100)?;
        let undo = opt_text(a, "undo", 64)?;

        if !undo.is_empty() {
            let before = self.apprentissage.refutations.len();
            self.apprentissage.refutations.retain(|r| {
                !(r.card_id == card_id && r.conversation_id == conversation_id && r.receipt == undo)
            });
            let removed = self.apprentissage.refutations.len() < before;
            if removed {
                let remaining = self
                    .apprentissage
                    .refutations
                    .iter()
                    .filter(|r| r.card_id == card_id)
                    .count();
                if remaining < 2
                    && let Some(c) = self
                        .apprentissage
                        .cards
                        .iter_mut()
                        .find(|c| c.id == card_id)
                    && c.status == "withdrawn"
                    && c.reason == "refuted"
                {
                    c.status = "kept";
                    c.reason = "";
                }
            }
            return Ok(json!({ "saved": removed }));
        }

        let works = opt_bool(a, "works", true)?;
        if !self.apprentissage.cards.iter().any(|c| c.id == card_id) {
            return Err(ERR_CARD_MISSING);
        }
        if works {
            return Ok(json!({ "saved": true, "receipt": "" }));
        }

        let receipt = team::guid()?;
        self.apprentissage.refutations.push(Refutation {
            card_id: card_id.to_owned(),
            conversation_id: conversation_id.to_owned(),
            receipt: receipt.clone(),
        });
        let count = self
            .apprentissage
            .refutations
            .iter()
            .filter(|r| r.card_id == card_id)
            .count();
        if count >= 2
            && let Some(c) = self
                .apprentissage
                .cards
                .iter_mut()
                .find(|c| c.id == card_id)
            && c.status == "kept"
        {
            c.status = "withdrawn";
            c.reason = "refuted";
        }
        Ok(json!({ "saved": true, "receipt": receipt }))
    }

    fn resolved_ticket_ids(&self) -> Vec<String> {
        self.table
            .rows()
            .iter()
            .filter(|r| is_resolved_with_solution(r))
            .map(|r| r[0].clone())
            .collect()
    }

    fn trial_view(&self) -> Value {
        let available = self.resolved_ticket_ids().len();
        let short_count = available.min(SHORT_TRIAL_MAX);
        let full_count = available.min(FULL_TRIAL_MAX);
        let lengths = json!({
            "short": { "questions": short_count, "seconds": Value::Null },
            "full": { "questions": full_count, "seconds": Value::Null }
        });

        let Some(run) = &self.apprentissage.trial else {
            return json!({
                "state": "none",
                "waiting": "",
                "asking": "",
                "note": "",
                "length": "",
                "started": Value::Null,
                "done": 0,
                "total": 0,
                "remaining": Value::Null,
                "items": [],
                "lengths": lengths
            });
        };

        let state = if run.running {
            "running"
        } else if run.over {
            "over"
        } else {
            "paused"
        };
        let items: Vec<Value> = run
            .items
            .iter()
            .map(|it| {
                json!({
                    "id": it.id,
                    "kind": "examen",
                    "asked": false,
                    "verdict": "",
                    "cause": "",
                    "place": "",
                    "corrected": false
                })
            })
            .collect();

        json!({
            "state": state,
            "waiting": "",
            "asking": "",
            "note": run.note,
            "length": run.length,
            "started": run.started,
            "done": 0,
            "total": run.items.len(),
            "remaining": Value::Null,
            "items": items,
            "lengths": lengths
        })
    }

    fn trial_start(&mut self, a: &Value) -> Local<Value> {
        if self.apprentissage.trial.as_ref().is_some_and(|t| t.running) {
            return Err(ERR_TRIAL_RUNNING);
        }
        let raw_len = opt_text(a, "length", 16)?;
        let (length, cap) = match raw_len {
            "" | "courte" => ("courte", SHORT_TRIAL_MAX),
            "complete" => ("complete", FULL_TRIAL_MAX),
            _ => return Err(ERR_TRIAL_LENGTH),
        };
        let resolved = self.resolved_ticket_ids();
        if resolved.is_empty() {
            return Err(ERR_NO_RESOLVED);
        }
        let items: Vec<TrialItem> = resolved
            .into_iter()
            .take(cap)
            .enumerate()
            .map(|(idx, ticket)| TrialItem {
                ticket,
                id: format!("E{:02}", idx + 1),
            })
            .collect();
        self.apprentissage.trial = Some(TrialRun {
            length,
            started: team::stamp(),
            running: true,
            over: false,
            note: TRIAL_SIM_NOTE,
            items,
        });
        Ok(self.trial_view())
    }

    fn trial_pause(&mut self) -> Value {
        if let Some(run) = &mut self.apprentissage.trial
            && run.running
        {
            run.running = false;
        }
        self.trial_view()
    }

    fn trial_finish(&mut self) -> Local<Value> {
        let run = self.apprentissage.trial.as_mut().ok_or(ERR_NO_TRIAL)?;
        run.running = false;
        run.over = true;
        run.note = "";
        Ok(self.trial_view())
    }
}

#[cfg(test)]
mod tests {
    use super::super::time;
    use super::*;

    fn demo() -> Demo {
        Demo::at(Value::Null, time("01/03/2024 08:00").unwrap()).unwrap()
    }

    #[test]
    fn study_manual_workflow_builds_real_cards_and_enforces_review_and_refutation() {
        let mut d = demo();
        let initial = d.apprentissage("study.view", &json!({}), 1).unwrap();
        assert_eq!(initial["available"], true);
        assert_eq!(initial["atRest"]["allowed"], false);
        assert_eq!(initial["cards"].as_array().unwrap().len(), 0);
        assert!(initial["next"].is_object());

        // Start manual study on next suggested subject (real resolved category from the 60 rows).
        let started = d.apprentissage("study.start", &json!({}), 1).unwrap();
        assert_eq!(started["started"], true);
        let view = d.apprentissage("study.view", &json!({}), 1).unwrap();
        let proposed = view["cards"].as_array().unwrap();
        assert_eq!(proposed.len(), 1);
        let card_id = proposed[0]["card"]["id"].as_str().unwrap().to_owned();
        assert_eq!(proposed[0]["card"]["status"], "proposed");
        assert_eq!(proposed[0]["card"]["reviewed"], false);
        assert!(proposed[0]["card"]["card"]["tickets"].as_u64().unwrap() >= 2);
        assert!(
            !proposed[0]["card"]["card"]["gestures"]
                .as_array()
                .unwrap()
                .is_empty()
        );
        assert!(proposed[0]["exam"].is_null());

        // Reject invalid verdict and empty correction.
        assert_eq!(
            d.apprentissage(
                "study.review",
                &json!({ "id": card_id, "verdict": "inconnu" }),
                1
            )
            .unwrap_err(),
            ERR_BAD_VERDICT
        );
        assert_eq!(
            d.apprentissage(
                "study.review",
                &json!({ "id": card_id, "verdict": "corrected", "signs": [], "causes": [], "gestures": [], "controls": [] }),
                1
            )
            .unwrap_err(),
            ERR_EMPTY_CARD
        );

        // Approve manually with correction.
        let reviewed = d
            .apprentissage(
                "study.review",
                &json!({
                    "id": card_id,
                    "verdict": "corrected",
                    "signs": ["Symptôme vérifié"],
                    "causes": ["Cause vérifiée"],
                    "gestures": ["Geste validé"],
                    "controls": ["Contrôle visuel"]
                }),
                1,
            )
            .unwrap();
        assert_eq!(reviewed["cards"].as_array().unwrap().len(), 0);
        assert_eq!(reviewed["topics"][0]["card"]["status"], "kept");
        assert_eq!(reviewed["topics"][0]["card"]["reviewed"], true);

        // Two refutations withdraw the card; undoing one restores it.
        let key = format!("{CARD_PREFIX}{card_id}");
        assert_eq!(
            d.apprentissage(
                "study.feedback",
                &json!({ "key": "ticket:4", "works": false }),
                1
            )
            .unwrap_err(),
            ERR_NOT_CARD
        );
        let r1 = d
            .apprentissage(
                "study.feedback",
                &json!({ "key": key, "conversationId": "c1", "works": false }),
                1,
            )
            .unwrap();
        let receipt1 = r1["receipt"].as_str().unwrap().to_owned();
        assert!(!receipt1.is_empty());
        let r2 = d
            .apprentissage(
                "study.feedback",
                &json!({ "key": key, "conversationId": "c2", "works": false }),
                1,
            )
            .unwrap();
        assert!(!r2["receipt"].as_str().unwrap().is_empty());
        let after_refute = d.apprentissage("study.view", &json!({}), 1).unwrap();
        assert_eq!(after_refute["topics"][0]["card"]["status"], "withdrawn");
        assert_eq!(after_refute["topics"][0]["card"]["reason"], "refuted");

        let undone = d
            .apprentissage(
                "study.feedback",
                &json!({ "key": key, "conversationId": "c1", "undo": receipt1 }),
                1,
            )
            .unwrap();
        assert_eq!(undone["saved"], true);
        let restored = d.apprentissage("study.view", &json!({}), 1).unwrap();
        assert_eq!(restored["topics"][0]["card"]["status"], "kept");
    }

    #[test]
    fn study_idle_and_few_tickets_do_not_invent_cards() {
        let mut d = demo();
        assert!(
            d.apprentissage("study.idle", &json!({ "enabled": "yes" }), 1)
                .is_err()
        );
        let idle = d
            .apprentissage("study.idle", &json!({ "enabled": true }), 1)
            .unwrap();
        assert_eq!(idle["atRest"]["allowed"], true);
        assert_eq!(idle["now"]["working"], false);

        d.apprentissage(
            "study.start",
            &json!({ "subject": "sujet-introuvable-xyz" }),
            1,
        )
        .unwrap();
        let v = d.apprentissage("study.view", &json!({}), 1).unwrap();
        assert_eq!(v["cards"].as_array().unwrap().len(), 0);
        assert_eq!(v["topics"][0]["outcome"], "few");
        assert!(v["topics"][0]["card"].is_null());

        let stopped = d.apprentissage("study.stop", &json!({}), 1).unwrap();
        assert_eq!(stopped["stopped"], false);
    }

    #[test]
    fn trial_lifecycle_prepares_real_items_without_inventing_answers() {
        let mut d = demo();
        let s0 = d.apprentissage("trial.state", &json!({}), 1).unwrap();
        assert_eq!(s0["state"], "none");
        assert_eq!(s0["lengths"]["short"]["questions"], SHORT_TRIAL_MAX);
        assert_eq!(s0["lengths"]["full"]["questions"], FULL_TRIAL_MAX);
        assert_eq!(
            d.apprentissage("trial.finish", &json!({}), 1).unwrap_err(),
            ERR_NO_TRIAL
        );
        assert_eq!(
            d.apprentissage("trial.start", &json!({ "length": "invalide" }), 1)
                .unwrap_err(),
            ERR_TRIAL_LENGTH
        );

        let started = d
            .apprentissage("trial.start", &json!({ "length": "courte" }), 1)
            .unwrap();
        assert_eq!(started["state"], "running");
        assert_eq!(started["done"], 0);
        assert_eq!(started["total"], SHORT_TRIAL_MAX);
        assert_eq!(
            d.apprentissage("trial.start", &json!({ "length": "courte" }), 1)
                .unwrap_err(),
            ERR_TRIAL_RUNNING
        );

        let paused = d.apprentissage("trial.pause", &json!({}), 1).unwrap();
        assert_eq!(paused["state"], "paused");
        assert_eq!(paused["done"], 0);

        let finished = d.apprentissage("trial.finish", &json!({}), 1).unwrap();
        assert_eq!(finished["state"], "over");
        assert_eq!(finished["done"], 0);
        assert_eq!(finished["note"], "");
    }

    #[test]
    fn trial_grade_enforces_verdict_validation_and_never_fabricates_unasked_grade() {
        let mut d = demo();
        assert_eq!(
            d.apprentissage(
                "trial.grade",
                &json!({"id": "E01", "verdict": "parfaite"}),
                1
            )
            .unwrap_err(),
            "Note inconnue."
        );
        assert!(
            d.apprentissage("trial.grade", &json!({"id": "E01", "verdict": "bonne"}), 1)
                .is_err()
        );
        d.apprentissage("trial.start", &json!({"length": "courte"}), 1)
            .unwrap();
        assert_eq!(
            d.apprentissage("trial.grade", &json!({"id": "E01", "verdict": "bonne"}), 1)
                .unwrap_err(),
            "Cette question n’a pas encore été posée."
        );
    }
}
