//! Offline runs use the same local sheet engine as the native tools window.
//! Only observed / skipped outcomes are reported, never a fabricated model grade.
use super::{BAD, Demo, Local, Value, json, team};
use crate::ui::{Role, bench};
pub(in crate::ui::original) const OPS: &[&str] = &[
    "relais.bench.load",
    "relais.bench.starter",
    "relais.bench.generate",
    "relais.bench.start",
    "relais.bench.next",
    "relais.bench.finish",
    "relais.bench.save",
    "relais.bench.template",
];
const EXPIRED: &str = "Ce passage du banc d’essai n’est plus actif. Relancez-le.";
#[derive(Default)]
pub(super) struct State {
    engine: bench::Bench,
    questions: Vec<Value>,
    run: Option<(String, u64)>,
    revision: u64,
    rows: Vec<Value>,
    report: Option<Vec<u8>>,
}
impl Demo {
    pub(in crate::ui::original) fn bench_report(
        &self,
        revision: u64,
        role: Role,
    ) -> Local<Vec<u8>> {
        let b = &self.banc;
        b.engine.check(&self.instance, role)?;
        if b.revision != revision {
            return Err(EXPIRED);
        }
        b.report.clone().ok_or("Terminez d’abord le passage.")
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
            "relais.bench.load" | "relais.bench.starter" | "relais.bench.generate" => {
                let (name, raw) = match op {
                    "relais.bench.load" => ("Questions JSON", bytes.to_owned()),
                    "relais.bench.starter" => {
                        ("Questions de démarrage", bench::template().into_bytes())
                    }
                    _ => {
                        let items=self.table.rows().iter().enumerate()
                            .filter(|(_,r)|matches!(r[2].as_str(),"Résolu"|"Clos") && !r[22].trim().is_empty())
                            .take(60).map(|(i,r)|json!({"id":format!("fiche-{}",i+1),"question":format!("Comment résoudre {} ?",r[1]),"categorie":"Historique","lectureGlpi":"interdite"})).collect::<Vec<_>>();
                        if items.is_empty() {
                            return Err("Aucune solution locale disponible.");
                        }
                        ("Titres des solutions de la simulation",serde_json::to_vec(&json!({"format":"glpi-aipilot-banc-questions/1","questions":items})).map_err(|_|BAD)?)
                    }
                };
                if b.run.is_some() && b.revision != rev {
                    *b = State::default()
                }
                let v: Value = crate::analytics::parse(&raw, 1024 * 1024).map_err(|_| BAD)?;
                let rows = v["questions"].as_array().ok_or(BAD)?;
                b.engine.load(&self.instance, role, &raw)?;
                b.questions=rows.iter().map(|q|json!({"id":q["id"],"categorie":q["categorie"],"question":if q["confidentiel"]==true{Value::Null}else{q["question"].clone()},"confidentielle":q["confidentiel"]==true,"enchaine":q["enchaine"]==true,"attendu":q.get("attendu").is_some()})).collect();
                b.rows.clear();
                b.report = None;
                b.revision = rev;
                Ok(
                    json!({"cancelled":false,"isolated":true,"name":name,"count":b.questions.len(),"questions":b.questions}),
                )
            }
            "relais.bench.start" => {
                b.engine.check(&self.instance, role)?;
                if rev != b.revision {
                    return Err(EXPIRED);
                }
                if a["paired"] == true || a["calibration"] == true {
                    return Ok(
                        json!({"unavailable":true,"model":"Comparaison de modèles indisponible en simulation"}),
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
                Ok(
                    json!({"runId":run,"total":b.engine.cursor().1,"model":"Fiches locales sans génération","folder":"Mémoire de la simulation"}),
                )
            }
            "relais.bench.next" | "relais.bench.finish" => {
                b.engine.check(&self.instance, role)?;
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
                    b.engine.next(role)?;
                    let (index, total, kind) = b.engine.cursor();
                    let verdict = match kind {
                        Some("traitee") => "observee",
                        Some("echec") => "erreur",
                        _ => "ignoree",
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
                let totals = json!({"questions":n,"reussies":0,"echouees":0,"erreurs":count("erreur"),"observees":count("observee"),"ignorees":count("ignoree"),"dureeMedianeS":median});
                let mut report: Value =
                    serde_json::from_slice(&b.engine.export()?).map_err(|_| BAD)?;
                report["totaux"] = totals.clone();
                report["questions"] = json!(b.rows);
                let text = serde_json::to_string_pretty(&report).map_err(|_| BAD)?;
                b.report = Some(text.as_bytes().to_owned());
                Ok(
                    json!({"folder":"En mémoire uniquement","report":text,"markdown":format!("## Fiches locales\n{n} étapes sans notation automatique."),"totals":totals}),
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
    fn only_a_current_run_may_advance_and_no_answers_leave_the_bench() {
        let mut d = Demo::open(Value::Null).unwrap();
        let data=br#"{"format":"glpi-aipilot-banc-questions/1","questions":[{"id":"cas","question":"privetexte","confidentiel":true,"lectureGlpi":"requise"}]}"#;
        let view = d.banc(OPS[0], &json!({}), 7, Role::Tech, data).unwrap();
        assert!(view["questions"][0]["question"].is_null());
        let run = d
            .banc(OPS[3], &json!({"caseIndex":0}), 7, Role::Tech, &[])
            .unwrap();
        assert!(d.banc(OPS[4], &run, 8, Role::Tech, &[]).is_err());
        assert!(d.banc(OPS[4], &run, 7, Role::User, &[]).is_err());
        let step = d.banc(OPS[4], &run, 7, Role::Tech, &[]).unwrap();
        assert_eq!(step["row"]["verdict"], "ignoree");
        assert_eq!(step["done"], true);
        d.banc(OPS[5], &run, 7, Role::Tech, &[]).unwrap();
        let out = String::from_utf8(d.bench_report(7, Role::Tech).unwrap()).unwrap();
        assert!(!out.contains("privetexte"));
        assert!(d.banc(OPS[4], &run, 7, Role::Tech, &[]).is_err());
    }
}
