//! Offline runs use the same local sheet engine as the native tools window.
//! Library runs use the local lexical scorer. They do not grade a language model.
use super::{BAD, Demo, Local, Value, json, team};
use crate::library::Library;
use crate::ui::{Role, bench};
type Source<'a> = (&'a Library, &'a dyn Fn() -> Role);
pub(in crate::ui::original) const OPS: &[&str] = &[
    "relais.bench.load",
    "relais.bench.starter",
    "relais.bench.generate",
    "relais.bench.exam",
    "relais.bench.start",
    "relais.bench.next",
    "relais.bench.finish",
    "relais.bench.save",
    "relais.bench.template",
];
const EXPIRED: &str = "Ce passage du banc d’essai n’est plus actif. Relancez-le.";
#[derive(Default)]
pub(in crate::ui::original) struct State {
    engine: bench::Bench,
    questions: Vec<Value>,
    replay: bool,
    run: Option<(String, u64)>,
    revision: u64,
    rows: Vec<Value>,
    report: Option<Vec<u8>>,
}
pub(in crate::ui::original) fn exam_settings(a: &Value) -> Local<(usize, usize)> {
    let whole = |key: &str, default: usize, max: usize| match a.get(key) {
        None | Some(Value::Null) => Ok(default),
        Some(n) => n
            .as_u64()
            .filter(|v| (1..=max as u64).contains(v))
            .map(|v| v as usize)
            .ok_or("Réglage de l’examen illisible."),
    };
    Ok((whole("questions", 20, 60)?, whole("numero", 1, 9999)?))
}
impl Demo {
    pub(in crate::ui::original) fn bench_report(
        &self,
        revision: u64,
        role: Role,
    ) -> Local<Vec<u8>> {
        self.banc.report(&self.instance, revision, role)
    }
    pub(in crate::ui::original) fn banc(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
        role: Role,
        bytes: &[u8],
    ) -> Local<Value> {
        let b = &mut self.banc;
        match op {
            "relais.bench.load"
            | "relais.bench.starter"
            | "relais.bench.generate"
            | "relais.bench.exam" => {
                let (name, raw) = match op {
                    "relais.bench.load" => ("Questions JSON".to_owned(), bytes.to_owned()),
                    "relais.bench.starter" => (
                        "Questions de démarrage".to_owned(),
                        bench::template().into_bytes(),
                    ),
                    "relais.bench.exam" => {
                        let (count, numero) = exam_settings(a)?;
                        let items = self
                            .table
                            .rows()
                            .iter()
                            .enumerate()
                            .filter(|(_, r)| {
                                matches!(r[2].as_str(), "Résolu" | "Clos")
                                    && !r[22].trim().is_empty()
                            })
                            .take(count)
                            .map(|(i, r)| {
                                json!({
                                    "id": format!("exam-{numero}-{:02}", i + 1),
                                    "question": format!("Résolution demandée pour : {}", r[1]),
                                    "categorie": "Examen",
                                    "confidentiel": true,
                                    "lectureGlpi": "interdite"
                                })
                            })
                            .collect::<Vec<_>>();
                        if items.is_empty() {
                            return Err(
                                "La bibliothèque locale ne contient pas encore de ticket résolu avec une solution assez détaillée pour préparer un examen.",
                            );
                        }
                        (
                            format!("Examen {numero} sur des tickets résolus"),
                            serde_json::to_vec(&json!({
                                "format": "glpi-aipilot-banc-questions/1",
                                "questions": items
                            }))
                            .map_err(|_| BAD)?,
                        )
                    }
                    _ => {
                        let items=self.table.rows().iter().enumerate()
                            .filter(|(_,r)|matches!(r[2].as_str(),"Résolu"|"Clos") && !r[22].trim().is_empty())
                            .take(200).map(|(i,r)|json!({"id":format!("fiche-{}",i+1),"confidentiel":true,"question":format!("Comment résoudre {} ?",r[1]),"categorie":"Historique","lectureGlpi":"interdite"})).collect::<Vec<_>>();
                        if items.is_empty() {
                            return Err("Aucune solution locale disponible.");
                        }
                        ("Titres des solutions de la simulation".to_owned(),serde_json::to_vec(&json!({"format":"glpi-aipilot-banc-questions/1","questions":items})).map_err(|_|BAD)?)
                    }
                };
                b.load(&self.instance, role, rev, &raw, &name)
            }
            _ => b.step(&self.instance, role, rev, op, a, None),
        }
    }
}
impl State {
    pub(in crate::ui::original) fn report(
        &self,
        site: &str,
        revision: u64,
        role: Role,
    ) -> Local<Vec<u8>> {
        let b = self;
        b.engine.check(site, role)?;
        if b.revision != revision {
            return Err(EXPIRED);
        }
        b.report.clone().ok_or("Terminez d’abord le passage.")
    }
    pub(in crate::ui::original) fn load(
        &mut self,
        site: &str,
        role: Role,
        rev: u64,
        raw: &[u8],
        name: &str,
    ) -> Local<Value> {
        let b = self;
        if b.run.is_some() && b.revision != rev {
            *b = State::default()
        }
        let v: Value = crate::analytics::parse(raw, 1024 * 1024).map_err(|_| BAD)?;
        let rows = v["questions"].as_array().ok_or(BAD)?;
        b.engine.load(site, role, raw)?;
        b.questions = rows
            .iter()
            .enumerate()
            .map(|(i, q)| {
                let private = q["confidentiel"] == true;
                let mut item = json!({"id":format!("cas-{:03}",i+1),"confidentielle":private,
                "enchaine":q["enchaine"]==true,"attendu":q.get("attendu").is_some()});
                if !private {
                    for key in ["id", "question", "categorie"] {
                        item[key] = q[key].clone();
                    }
                }
                item
            })
            .collect();
        b.rows.clear();
        b.report = None;
        b.revision = rev;
        b.replay = name == "Journal d’essai";
        Ok(
            json!({"cancelled":false,"localOnly":true,"name":name,"count":b.questions.len(),"questions":b.questions}),
        )
    }
    // A replay contains private questions. Only restore their positions in
    // Settings. Never re-send the question, category, ticket or local title.
    pub(in crate::ui::original) fn replay_view(
        &self,
        site: &str,
        role: Role,
        rev: u64,
    ) -> Option<Value> {
        if self.uses_library()
            || !self.replay
            || self.run.is_some()
            || self.revision != rev
            || self.engine.check(site, role).is_err()
        {
            return None;
        }
        let positions = self
            .questions
            .iter()
            .map(|q| json!({"enchaine":q["enchaine"],"confidentielle":true}))
            .collect::<Vec<_>>();
        Some(
            json!({"localOnly":true,"name":"Journal d’essai","count":positions.len(),"questions":positions}),
        )
    }
    pub(in crate::ui::original) fn uses_library(&self) -> bool {
        self.engine.paper().is_some()
    }
    pub(in crate::ui::original) fn step(
        &mut self,
        site: &str,
        role: Role,
        rev: u64,
        op: &str,
        a: &Value,
        source: Option<Source<'_>>,
    ) -> Local<Value> {
        let b = self;
        if matches!(op, "relais.bench.generate" | "relais.bench.exam") {
            let (db, current) = source.ok_or(BAD)?;
            if current() != role {
                return Err(EXPIRED);
            }
            let setting = (op == "relais.bench.exam")
                .then(|| exam_settings(a))
                .transpose()?;
            let paper = db.paper(setting, current)?;
            if current() != role {
                return Err(EXPIRED);
            }
            let name = setting.map_or_else(
                || "Historique de la bibliothèque".to_owned(),
                |(_, n)| format!("Examen {n} sur des tickets résolus"),
            );
            let questions=paper.items.iter().map(|item|json!({"id":item.id,"question":null,"confidentielle":true,"enchaine":false,"attendu":true})).collect::<Vec<_>>();
            if b.revision != rev {
                *b = State::default()
            }
            b.engine.generate(site, role, paper)?;
            b.questions = questions;
            b.revision = rev;
            b.replay = false;
            b.rows.clear();
            b.report = None;
            b.run = None;
            return Ok(
                json!({"cancelled":false,"localOnly":true,"name":name,"count":b.questions.len(),"questions":b.questions}),
            );
        }
        let library = b.engine.paper().is_some();
        if let Some(paper) = b.engine.paper() {
            let (db, current) = source.ok_or(EXPIRED)?;
            if current() != role || b.revision != rev {
                return Err(EXPIRED);
            }
            if let Err(e) = paper.check(db) {
                *b = State::default();
                return Err(e);
            }
        }
        match op {
            "relais.bench.start" => {
                b.engine.check(site, role)?;
                if rev != b.revision {
                    return Err(EXPIRED);
                }
                if a["paired"] == true || a["calibration"] == true {
                    return Ok(
                        json!({"unavailable":true,"model":"Comparaison de modèles indisponible dans le banc local"}),
                    );
                }
                if a["includeTexts"] == true || a.get("source").is_some_and(|v| v != "cache") {
                    return Err("Choisissez la bibliothèque locale sans export des textes.");
                }
                let sel = match a.get("caseIndex") {
                    Some(i) => (i
                        .as_u64()
                        .filter(|n| *n < b.questions.len() as u64)
                        .ok_or(BAD)?
                        + 1)
                    .to_string(),
                    None => String::new(),
                };
                let run = team::guid()?;
                b.engine.start(&sel)?;
                b.run = Some((run.clone(), rev));
                b.rows.clear();
                b.report = None;
                let model = if library {
                    "Recherche lexicale dans la bibliothèque locale"
                } else {
                    "Fiches locales sans génération"
                };
                Ok(
                    json!({"runId":run,"total":b.engine.cursor().1,"model":model,"folder":"Mémoire du poste"}),
                )
            }
            "relais.bench.next" | "relais.bench.finish" => {
                b.engine.check(site, role)?;
                if !b
                    .run
                    .as_ref()
                    .is_some_and(|(id, r)| *r == rev && a["runId"] == *id)
                {
                    return Err(EXPIRED);
                }
                if op.ends_with(".next") {
                    let Some(idx) = b.engine.current_index() else {
                        return Ok(
                            json!({"done":true,"index":b.rows.len(),"total":b.rows.len(),"row":null}),
                        );
                    };
                    let start = std::time::Instant::now();
                    if library {
                        let (db, current) = source.ok_or(EXPIRED)?;
                        b.engine.next_paper(db, current)?;
                    } else {
                        b.engine.next(role)?;
                    }
                    let (index, total, kind) = b.engine.cursor();
                    let verdict = match b.engine.last_mark() {
                        Some(mark) if mark["citationAttendue"] == true => "reussie",
                        Some(mark) if mark["citationAttendue"] == false => "echouee",
                        _ => match kind {
                            Some("traitee") => "observee",
                            Some("echec") => "erreur",
                            _ => "ignoree",
                        },
                    };
                    let row = json!({"id":b.questions[idx]["id"],"verdict":verdict,"dureeS":start.elapsed().as_secs_f64(),"etape":kind});
                    b.rows.push(row.clone());
                    return Ok(json!({"done":index==total,"index":index,"total":total,"row":row}));
                }
                b.engine.finish()?;
                b.run = None;
                let count = |v: &str| b.rows.iter().filter(|r| r["verdict"] == v).count();
                let mut times = b
                    .rows
                    .iter()
                    .filter_map(|r| r["dureeS"].as_f64())
                    .collect::<Vec<_>>();
                times.sort_by(f64::total_cmp);
                let n = times.len();
                let median = if n == 0 {
                    0.0
                } else {
                    (times[(n - 1) / 2] + times[n / 2]) / 2.0
                };
                let mut totals = json!({"questions":n,"reussies":count("reussie"),"echouees":count("echouee"),"erreurs":count("erreur"),"observees":count("observee"),"ignorees":count("ignoree"),"dureeMedianeS":median});
                let mut report: Value =
                    serde_json::from_slice(&b.engine.export()?).map_err(|_| BAD)?;
                if library {
                    report["moteur"] = json!("bibliothèque locale, recherche lexicale");
                    if report["historique"] == true {
                        totals["ticketsAttendus"] = json!(n);
                        totals["ticketsAttendusTrouves"] = totals["reussies"].clone();
                    } else {
                        totals["examen"] = report["totaux"].take();
                    }
                }
                report["totaux"] = totals.clone();
                report["questions"] = json!(b.rows);
                let text = serde_json::to_string_pretty(&report).map_err(|_| BAD)?;
                b.report = Some(text.as_bytes().to_owned());
                let summary = if library {
                    format!(
                        "## Bibliothèque locale\n{n} étapes de recherche lexicale, sans génération."
                    )
                } else {
                    format!("## Fiches locales\n{n} étapes sans notation automatique.")
                };
                Ok(
                    json!({"folder":"En mémoire uniquement","report":text,"markdown":summary,"totals":totals}),
                )
            }
            _ => Err(BAD),
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn current_library_history_and_blind_exam_with_no_leaked_tickets() {
        use crate::library::paper::tests::insert;
        let root = std::env::temp_dir().join(team::guid().unwrap());
        let site = "https://fixture.example/glpi/";
        let tech = || Role::Tech;
        let mut db = Library::open(&root, site.trim_end_matches('/'), tech()).unwrap();
        let mut b = State::default();
        let run = |b: &mut State, db: &Library, op: &str, a: &Value| {
            b.step(site, tech(), 2, op, a, Some((db, &tech)))
        };
        assert!(run(&mut b, &db, "relais.bench.generate", &json!({})).is_err());
        for (n, status) in [(1, 5), (11, 1), (98, 6), (100, 5), (110, 6)] {
            insert(&mut db, n, status)
        }
        for op in ["relais.bench.generate", "relais.bench.exam"] {
            let exam = op.ends_with("exam");
            let view = run(&mut b, &db, op, &json!({"numero":2,"questions":2})).unwrap();
            let count = view["count"].as_u64().unwrap();
            if exam {
                assert!((1..=2).contains(&count))
            } else {
                assert_eq!(count, 4)
            }
            assert!(
                view["questions"]
                    .as_array()
                    .unwrap()
                    .iter()
                    .all(|q| q["confidentielle"] == true && q["question"].is_null())
            );
            assert!(run(&mut b, &db, "relais.bench.start", &json!({"source":"live"})).is_err());
            let pass = run(
                &mut b,
                &db,
                "relais.bench.start",
                &json!({"source":"cache"}),
            )
            .unwrap();
            assert!(
                b.step(
                    site,
                    tech(),
                    2,
                    "relais.bench.next",
                    &pass,
                    Some((&db, &|| Role::User))
                )
                .is_err()
            );
            for n in 1..=count {
                let step = run(&mut b, &db, "relais.bench.next", &pass).unwrap();
                assert_eq!(step["index"], n);
                assert_eq!(step["done"], n == count);
            }
            let end = run(&mut b, &db, "relais.bench.finish", &pass).unwrap();
            let text = end["report"].as_str().unwrap();
            let public: Value = serde_json::from_str(text).unwrap();
            assert_eq!(
                public["evaluations"].as_array().unwrap().len(),
                count as usize
            );
            if exam {
                assert!(public["totaux"]["examen"]["comptees"].is_number())
            } else {
                assert_eq!(public["totaux"]["ticketsAttendus"], count);
                assert_eq!(
                    public["totaux"]["reussies"].as_u64().unwrap()
                        + public["totaux"]["echouees"].as_u64().unwrap(),
                    count
                )
            }
            for private in ["Atlas", "bloqué", "fixture.example", "Ticket #"] {
                assert!(!view.to_string().contains(private) && !text.contains(private))
            }
        }
        let pass = run(
            &mut b,
            &db,
            "relais.bench.start",
            &json!({"source":"cache"}),
        )
        .unwrap();
        insert(&mut db, 220, 5);
        assert!(run(&mut b, &db, "relais.bench.next", &pass).is_err());
        assert!(!b.uses_library());
        assert!(b.report(site, 2, tech()).is_err());
        drop(db);
        std::fs::remove_dir_all(root).unwrap();
    }
    #[test]
    fn only_a_current_run_may_advance_and_no_answers_leave_the_bench() {
        let mut d = Demo::open(Value::Null).unwrap();
        let data=br#"{"format":"glpi-aipilot-banc-questions/1","questions":[{"id":"cas","question":"privetexte","confidentiel":true,"lectureGlpi":"requise"}]}"#;
        let view = d
            .banc("relais.bench.load", &json!({}), 7, Role::Tech, data)
            .unwrap();
        assert!(view["questions"][0]["question"].is_null());
        let run = d
            .banc(
                "relais.bench.start",
                &json!({"caseIndex":0}),
                7,
                Role::Tech,
                &[],
            )
            .unwrap();
        assert!(
            d.banc("relais.bench.next", &run, 8, Role::Tech, &[])
                .is_err()
        );
        assert!(
            d.banc("relais.bench.next", &run, 7, Role::User, &[])
                .is_err()
        );
        let step = d
            .banc("relais.bench.next", &run, 7, Role::Tech, &[])
            .unwrap();
        assert_eq!(step["row"]["verdict"], "ignoree");
        assert_eq!(step["done"], true);
        d.banc("relais.bench.finish", &run, 7, Role::Tech, &[])
            .unwrap();
        let out = String::from_utf8(d.bench_report(7, Role::Tech).unwrap()).unwrap();
        assert!(!out.contains("privetexte"));
        assert!(
            d.banc("relais.bench.next", &run, 7, Role::Tech, &[])
                .is_err()
        );
    }

    #[test]
    fn generated_demo_titles_are_private_and_reloading_cannot_replace_a_running_trial() {
        let mut d = Demo::open(Value::Null).unwrap();
        let data = d
            .banc("relais.bench.generate", &json!({}), 7, Role::Tech, &[])
            .unwrap();
        let rows = data["questions"].as_array().unwrap();
        assert!(!rows.is_empty());
        assert!(rows.iter().all(|q| q["confidentielle"] == true
            && q["question"].is_null()
            && q["categorie"].is_null()));
        let pass = d
            .banc(
                "relais.bench.start",
                &json!({"source":"cache","caseIndex":0}),
                7,
                Role::Tech,
                &[],
            )
            .unwrap();
        for op in [
            "relais.bench.generate",
            "relais.bench.exam",
            "relais.bench.starter",
            "relais.bench.start",
        ] {
            assert!(d.banc(op, &json!({}), 7, Role::Tech, &[]).is_err());
        }
        let next = d
            .banc("relais.bench.next", &pass, 7, Role::Tech, &[])
            .unwrap();
        assert_eq!(next["row"]["id"], rows[0]["id"]);
        assert_eq!(next["done"], true);
        d.banc("relais.bench.finish", &pass, 7, Role::Tech, &[])
            .unwrap();
        d.banc("relais.bench.starter", &json!({}), 7, Role::Tech, &[])
            .unwrap();
        assert!(
            d.banc("relais.bench.next", &pass, 7, Role::Tech, &[])
                .is_err()
        );
    }
    #[test]
    fn bench_exam_validates_bounds_and_keeps_questions_confidential() {
        let mut d = Demo::open(Value::Null).unwrap();
        assert_eq!(
            d.banc(
                "relais.bench.exam",
                &json!({"numero": 0}),
                3,
                Role::Tech,
                &[]
            )
            .unwrap_err(),
            "Réglage de l’examen illisible."
        );
        assert_eq!(
            d.banc(
                "relais.bench.exam",
                &json!({"questions": 999}),
                3,
                Role::Tech,
                &[]
            )
            .unwrap_err(),
            "Réglage de l’examen illisible."
        );
        let exam = d
            .banc(
                "relais.bench.exam",
                &json!({"numero": 2, "questions": 5}),
                3,
                Role::Tech,
                &[],
            )
            .unwrap();
        assert_eq!(exam["name"], "Examen 2 sur des tickets résolus");
        assert!(exam["count"].as_u64().unwrap() >= 1);
        assert!(exam["questions"][0]["question"].is_null());
        assert_eq!(exam["questions"][0]["confidentielle"], true);
    }
}
