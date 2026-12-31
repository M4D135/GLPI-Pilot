//! The same query, evidence checks, pinned model and CUDA/CPU path as the
//! original assistant. No agent actions, conversation storage or learning.
use super::*;
use glpi_pilot::{
    context::plain,
    models::{engine, local},
    sheets,
};
use std::collections::BTreeSet;

pub(super) struct Engine {
    pub model: Option<String>,
    pub reasoning: &'static str,
    tuning: Option<[u32; 4]>,
}
fn tuning(v: &Value) -> Local<Option<[u32; 4]>> {
    if v.is_null() {
        return Ok(None);
    }
    const NAMES: [&str; 4] = ["threads", "batchThreads", "batch", "microBatch"];
    const BAD: &str = "Réglage du moteur illisible.";
    if v.as_object()
        .ok_or(BAD)?
        .keys()
        .any(|k| !NAMES.contains(&k.as_str()))
    {
        return Err(BAD);
    }
    let mut args = [None; 4];
    for (i, key) in NAMES.into_iter().enumerate() {
        if v[key].is_null() {
            continue;
        }
        args[i] = Some(
            v[key]
                .as_i64()
                .and_then(|n| i32::try_from(n).ok())
                .ok_or("Réglage du moteur : chaque valeur est un nombre entier ou reste vide.")?,
        );
    }
    if args.iter().all(Option::is_none) {
        return Ok(None);
    }
    let [t, tb, b, ub] = args;
    let t = t.unwrap_or_else(|| {
        engine::threads_for(
            std::thread::available_parallelism().map_or(1, |n| n.get() as u32),
            true,
        ) as i32
    });
    let b = b.unwrap_or(256);
    let tb = tb.unwrap_or(t);
    let ub = ub.unwrap_or(b.min(128));
    if !(1..=64).contains(&t) {
        return Err("Réglage du moteur : -t accepte un entier de 1 à 64.");
    }
    if !(32..=4096).contains(&b) {
        return Err("Réglage du moteur : -b accepte un entier de 32 à 4096.");
    }
    if !(1..=64).contains(&tb) {
        return Err("Réglage du moteur : -tb accepte un entier de 1 à 64.");
    }
    if !(32..=4096).contains(&ub) {
        return Err("Réglage du moteur : -ub accepte un entier de 32 à 4096.");
    }
    if ub > b {
        return Err("Réglage du moteur : -ub ne peut pas dépasser -b.");
    }
    Ok(Some([t as u32, tb as u32, b as u32, ub as u32]))
}

impl Engine {
    pub(super) fn new(a: &Value) -> Local<Option<Self>> {
        let reasoning = match text(a, "reasoning") {
            "fast" => "fast",
            "" | "balanced" => "balanced",
            "deep" => "deep",
            _ => return Err("Mode de raisonnement inconnu."),
        };
        let tuning = tuning(&a["tuning"])?;
        let model = if a["searchOnly"] == true {
            None
        } else {
            let Ok((_, id)) = crate::assistant::pack().and_then(|p| workspace::model::resolve(&p))
            else {
                return Ok(None);
            };
            let requested = text(a, "modelId");
            if !requested.is_empty() && requested != id {
                return Ok(None);
            }
            Some(id)
        };
        Ok(Some(Engine {
            model,
            reasoning,
            tuning,
        }))
    }
    pub(super) fn label(&self) -> &str {
        self.model.as_deref().unwrap_or("Recherche seule")
    }
    pub(super) fn tuning_label(&self) -> String {
        self.tuning.map_or_else(String::new, |[t, tb, b, ub]| {
            format!("-t {t} -tb {tb} -b {b} -ub {ub}")
        })
    }
    fn configure<S>(&self, mut job: local::Prepared<S>) -> local::Prepared<S> {
        if let Some(values) = self.tuning {
            for (name, value) in ["-t", "-tb", "-b", "-ub"].into_iter().zip(values) {
                if let Some(index) = job.args.windows(2).position(|pair| pair[0] == name) {
                    job.args[index + 1] = value.to_string();
                } else {
                    job.args.extend([name.into(), value.to_string()]);
                }
            }
        }
        job
    }
    fn generate(
        &self,
        input: &str,
        evidence: &Evidence,
        check: &dyn Fn() -> Local<()>,
    ) -> Local<(String, Value)> {
        check()?;
        let (root, id) = workspace::model::resolve(&crate::assistant::pack()?)?;
        if self.model.as_ref() != Some(&id) {
            return Err(CHANGED);
        }
        let start = AtomicBool::new(false);
        let cancelled = || check().is_err();
        let (model, answer, metrics) = match evidence {
            Evidence::Sheet { .. } => {
                let (name, answer, timing, _) =
                    crate::ui::cuda::generate(&start, cancelled, |pipe, stop| {
                        local::prepare(&root, Some(&id), input, pipe, stop)
                            .map(|p| self.configure(p))
                    })?;
                (name, answer, timing)
            }
            Evidence::Ticket { title, quote } | Evidence::Guide { title, quote } => {
                let (name, answer, timing, ()) =
                    crate::ui::cuda::generate(&start, cancelled, |pipe, stop| {
                        if matches!(evidence, Evidence::Ticket { .. }) {
                            local::prepare_ticket(&root, &id, pipe, stop, input, title, quote)
                        } else {
                            local::prepare_guide(&root, &id, pipe, stop, input, title, quote)
                        }
                        .map(|p| self.configure(p))
                    })?;
                (name, answer, timing)
            }
        };
        check()?;
        if answer.trim().is_empty() {
            return Err("Réponse locale vide.");
        }
        Ok((
            answer,
            json!({"moteur":"processus court","modele":model,
            "chargementMs":metrics.load_ms,"tokensPrompt":metrics.prompt_tokens,
            "lecturePromptMs":metrics.prompt_ms,"tokensGeneres":metrics.generated_tokens,
            "generationMs":metrics.generation_ms,"surcoutMs":metrics.overhead_ms}),
        ))
    }
}
enum Evidence {
    Ticket { title: String, quote: String },
    Guide { title: String, quote: String },
    Sheet { quote: String },
}
impl Evidence {
    fn quote(&self) -> &str {
        match self {
            Self::Ticket { quote, .. } | Self::Guide { quote, .. } | Self::Sheet { quote } => quote,
        }
    }
}

#[derive(Default)]
pub(super) struct Observation {
    pub answer: String,
    pub sources: Vec<Value>,
    pub candidates: Vec<String>,
    pub cited: Vec<String>,
    pub documents: usize,
    pub tried: bool,
    pub verified: bool,
    pub generations: Vec<Value>,
    pub skipped: Option<&'static str>,
    pub failed: bool,
    pub seconds: f64,
    pub sheet: bool,
}
fn skip(q: &Value, continued: bool) -> Option<&'static str> {
    let query = text(q, "question");
    let tools = judge::list(&q["attendu"]["outil"]);
    if glpi_pilot::ticket::requests_action(query) {
        Some("Demande de modification : le banc d’essai ne prépare aucune écriture dans GLPI.")
    } else if !tools.is_empty()
        && !tools
            .iter()
            .any(|t| matches!(*t, "solutions" | "finish" | "clarify"))
    {
        Some("Question posée à GLPI lui-même : elle se rejoue avec GLPI en direct.")
    } else if query.encode_utf16().count() > 600 {
        Some("Question de plus de 600 caractères : la bibliothèque locale ne la lit pas.")
    } else if q["enchaine"] == true && !continued {
        Some(
            "La question précédente n’a pas laissé de conversation : cette question enchaînée n’est pas rejouée.",
        )
    } else {
        None
    }
}
impl Turn {
    fn read(
        &self,
        s: &Sources,
        input: &str,
        seen: &mut Observation,
        check: &dyn Fn() -> Local<()>,
    ) -> Local<()> {
        let p = &self.plan;
        let item = p
            .set
            .paper
            .as_ref()
            .and_then(|set| set.items.get(self.number));
        let hidden = |id: &str| item.is_some_and(|q| q.hidden(id));
        let wide = p.trial == "wide" || p.trial == "adaptive" && !Paper::contains_code(input);
        let hits = s.db.filtered_answer(input, p.role, check, hidden, wide)?;
        seen.answer = text(&hits, "message").into();
        let rows = hits["sources"].as_array().ok_or(team::IO)?;
        let mut evidence = None;
        for row in rows {
            check()?;
            let id = text(&row["ticket"], "id");
            if hidden(id) {
                return Err(CHANGED);
            }
            seen.candidates.push(id.into());
            if p.engine.model.is_some() && evidence.is_some() {
                continue;
            }
            let key = text(row, "key");
            let e =
                s.db.cited_solution(p.role, key, id.parse().map_err(|_| CHANGED)?)?;
            if row["revision"] != e.revision || row["excerpt"] != e.solution {
                return Err(CHANGED);
            }
            seen.cited.push(id.into());
            seen.sources.push(row.clone());
            seen.answer.push('\n');
            seen.answer.push_str(&e.solution);
            if evidence.is_none() {
                evidence = Some(Evidence::Ticket {
                    title: e.title,
                    quote: e.solution,
                });
            }
        }
        // An examination must not find the withheld ticket through an imported copy.
        if evidence.is_none()
            && !item.is_some_and(|it| it.exam())
            && let Some(guides) = &s.guides
        {
            let mut ids = BTreeSet::new();
            for hit in guides
                .search(input, || if check().is_ok() { p.role } else { Role::User })?
                .into_iter()
                .take(if p.engine.model.is_some() { 1 } else { 5 })
            {
                check()?;
                if evidence.is_none() {
                    seen.answer.clear();
                    evidence = Some(Evidence::Guide {
                        title: hit.title.clone(),
                        quote: hit.text.clone(),
                    });
                }
                ids.insert(hit.document.clone());
                seen.sources.push(json!({"key":hit.document,"title":hit.title,"excerpt":hit.text,"verifiedSolution":false}));
                seen.answer.push_str(&hit.text);
                seen.answer.push('\n');
            }
            seen.documents = ids.len();
        }
        if evidence.is_none()
            && p.sheets
            && let Some(hit) = sheets::suggestions(sheets::all(), input, None).first()
        {
            seen.sheet = true;
            seen.answer = hit.sheet.answer.clone();
            evidence = Some(Evidence::Sheet {
                quote: hit.sheet.answer.clone(),
            });
        }
        if let Some(source) = evidence
            && p.engine.model.is_some()
        {
            seen.tried = true;
            match p.engine.generate(input, &source, check) {
                Ok((answer, timing)) => {
                    // Only a verbatim grounded extract earns the verified synthesis flag.
                    // A free answer still faces the examiner and every annotated criterion.
                    seen.verified = plain(source.quote()).contains(&plain(&answer));
                    seen.generations.push(timing);
                    seen.answer = answer;
                }
                Err(e) if matches!(e, CHANGED | STOP) => return Err(e),
                Err(_) => {
                    check()?;
                    seen.failed = true;
                    seen.answer.clear();
                    seen.cited.clear();
                    seen.sources.clear();
                    seen.documents = 0;
                }
            }
        }
        Ok(())
    }
    pub(super) fn run(self, scope: &Scope, check: impl Fn() -> Local<()>) -> Local<Output> {
        check()?;
        let p = &self.plan;
        if scope.role != p.role {
            return Err(CHANGED);
        }
        let q = &p.set.questions[self.number];
        let started = Instant::now();
        let mut seen = Observation {
            skipped: skip(q, self.previous.is_some()),
            ..Default::default()
        };
        let mut conversation = None;
        let s = Sources::open(scope, p.documents)?;
        if s.stamp(p.sheets)? != p.stamp {
            return Err(CHANGED);
        }
        if seen.skipped.is_none() {
            if let Some(paper) = &p.set.paper {
                paper.check(&s.db)?;
            }
            let mut query = text(q, "question").to_owned();
            if q["enchaine"] == true
                && let Some(prev) = self.previous.as_deref()
            {
                let joined = format!("{prev} {query}");
                if joined.encode_utf16().count() <= 600 {
                    query = joined;
                }
            }
            self.read(&s, &query, &mut seen, &check)?;
            if !seen.failed {
                conversation = Some(query);
            }
        }
        check()?;
        seen.seconds = started.elapsed().as_secs_f64();
        let mark = p
            .set
            .paper
            .as_ref()
            .filter(|paper| paper.setting.is_some() && seen.skipped.is_none())
            .map(|paper| {
                paper.grade(
                    self.number,
                    &seen.answer,
                    &seen.candidates,
                    &seen.cited,
                    seen.failed,
                )
            })
            .transpose()?;
        let view = judge::row(q, &seen, mark, p.texts);
        let private = json!({"id":q["id"],"question":q["question"],"reponseComplete":seen.answer,"sourcesCompletes":seen.sources,"evaluation":view});
        Ok(Output {
            run: self.run,
            index: self.index,
            conversation,
            view,
            private,
        })
    }
}
