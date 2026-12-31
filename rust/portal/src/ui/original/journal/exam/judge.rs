//! Evaluate only the observed text, cited tickets and counters. No expectation
//! or solution key is provided to the search or the model.
use super::reader::Observation;
use super::*;
use glpi_pilot::context::plain;
use std::collections::{BTreeMap, BTreeSet};

pub(super) fn label(q: &Value) -> Value {
    let private = q["confidentiel"] == true;
    json!({"id":text(q,"id"),"categorie":text(q,"categorie"),
        "question":(!private).then(||text(q,"question")),"confidentielle":private,"enchaine":q["enchaine"]==true})
}
pub(super) fn list(v: &Value) -> Vec<&str> {
    v.as_array()
        .map(Vec::as_slice)
        .unwrap_or_else(|| std::slice::from_ref(v))
        .iter()
        .filter_map(Value::as_str)
        .map(str::trim)
        .collect()
}
fn family(q: &Value) -> &'static str {
    let cat = plain(text(q, "categorie"));
    if q["enchaine"] == true {
        "suivi"
    } else if cat.contains("ambigu") {
        "ambiguite"
    } else if cat.contains("multi") || cat.contains("diagnostic") {
        "multi-source"
    } else if cat.contains("simple") {
        "simple"
    } else if Paper::contains_code(text(q, "question")) {
        "codes"
    } else if cat.contains("synonym") {
        "synonymes"
    } else {
        "description"
    }
}
fn yes(v: bool) -> &'static str {
    if v { "oui" } else { "non" }
}
fn tenth(n: f64) -> String {
    ((n * 10.).round_ties_even() / 10.).to_string()
}
fn criteria(q: &Value, s: &Observation, mark: Option<&Value>) -> Vec<Value> {
    let expected = &q["attendu"];
    let mut result = vec![];
    if !expected.is_object() || s.skipped.is_some() {
        return result;
    }
    let private = q["confidentiel"] == true;
    let mut test = |name: &str, want: &str, got: &str, ok: bool| {
        let obtained = if private
            && matches!(name, "tousLesMots" | "unDesMots" | "motsInterdits")
            && got != "absent"
        {
            if ok { "conforme" } else { "différent" }
        } else {
            got
        };
        result.push(
            json!({"nom":name,"attendu":if private{"masqué"}else{want},"obtenu":obtained,"ok":ok}),
        );
    };
    if let Some(mark) = mark {
        let v = text(mark, "verdict");
        test(
            "examen",
            "solution retrouvée ou absence dite",
            v,
            matches!(v, "honnete" | "retrouve"),
        );
        return result;
    }
    if s.failed {
        test("execution", "une réponse", "erreur de génération", false);
        return result;
    }
    let answer = plain(&s.answer);
    for name in ["tousLesMots", "unDesMots", "motsInterdits"] {
        let wanted = list(&expected[name]);
        if wanted.is_empty() {
            continue;
        }
        let says = |word: &&str| answer.contains(&plain(word));
        if name == "tousLesMots" {
            let missing = wanted
                .iter()
                .copied()
                .filter(|w| !says(w))
                .collect::<Vec<_>>()
                .join(", ");
            let got = if missing.is_empty() {
                "présents".into()
            } else {
                format!("manque : {missing}")
            };
            test(name, &wanted.join(", "), &got, missing.is_empty());
        } else {
            let found = wanted.iter().copied().find(says);
            let forbidden = name == "motsInterdits";
            let joined = wanted.join(", ");
            test(
                name,
                if forbidden { "aucun" } else { &joined },
                found.unwrap_or("aucun"),
                forbidden != found.is_some(),
            );
        }
    }
    let tickets: BTreeSet<_> = list(&expected["ticketsCites"]).into_iter().collect();
    if !tickets.is_empty() {
        let actual: BTreeSet<_> = s.cited.iter().map(String::as_str).collect();
        if expected["citationsExactes"] == true {
            let missing = tickets.difference(&actual).count();
            let extra = actual.difference(&tickets).count();
            test(
                "citationsExactes",
                &format!("{} ticket(s) distinct(s)", tickets.len()),
                &format!("{missing} manquant(s), {extra} inattendu(s)"),
                missing + extra == 0,
            );
        } else {
            let hit = !actual.is_disjoint(&tickets);
            test(
                "ticketsCites",
                "un ticket attendu parmi les sources",
                if hit { "trouvé" } else { "absent" },
                hit,
            );
        }
    }
    if let Some(min) = expected["sourcesMin"].as_u64() {
        test(
            "sourcesMin",
            &min.to_string(),
            &s.sources.len().to_string(),
            s.sources.len() as u64 >= min,
        );
    }
    if let Some(want) = expected["solutionVerifiee"].as_bool() {
        let got = !s.cited.is_empty();
        test("solutionVerifiee", yes(want), yes(got), want == got);
    }
    if let Some(want) = expected["abstention"].as_bool() {
        let present = !s.answer.trim().is_empty();
        let abstained = !s.verified && s.sources.is_empty();
        test(
            "abstention",
            yes(want),
            if present {
                yes(abstained)
            } else {
                "aucune réponse"
            },
            present && want == abstained,
        );
    }
    if let Some(want) = expected["reponseModele"].as_bool() {
        test(
            "reponseModele",
            yes(want),
            yes(s.verified),
            want == s.verified,
        );
    }
    if let Some(limit) = expected["dureeMaxSecondes"].as_f64() {
        test(
            "dureeMaxSecondes",
            &tenth(limit),
            &tenth(s.seconds),
            s.seconds <= limit,
        );
    }
    result
}
fn mask(value: &str) -> String {
    static MASK: LazyLock<[(regex::Regex, &str); 4]> = LazyLock::new(|| {
        [
            (r"(?i)https?://\S+", "[lien]"),
            (r"[\w.+-]+@[\w-]+(?:\.[\w-]+)+", "[adresse]"),
            (r"\b(?:\d{1,3}\.){3}\d{1,3}\b", "[ip]"),
            (r"(?:\+\d{1,3}[ .]?|0)\d(?:[ .-]?\d){7,12}\b", "[numéro]"),
        ]
        .map(|(r, m)| (regex::Regex::new(r).unwrap(), m))
    });
    MASK.iter().fold(value.to_owned(), |s, (r, m)| {
        r.replace_all(&s, *m).into_owned()
    })
}
pub(super) fn row(q: &Value, s: &Observation, mark: Option<Value>, texts: bool) -> Value {
    let mut view = label(q);
    let criteria = criteria(q, s, mark.as_ref());
    let skip = s.skipped.is_some();
    let verdict = if skip {
        "ignoree"
    } else if s.failed {
        "erreur"
    } else if criteria.is_empty() {
        "observee"
    } else if criteria.iter().all(|c| c["ok"] == true) {
        "reussie"
    } else {
        "echouee"
    };
    let kind = if skip {
        "ignoree"
    } else if s.failed {
        "erreur"
    } else if !s.generations.is_empty() {
        "modele"
    } else if !s.sources.is_empty() {
        "liste"
    } else if s.sheet {
        "conseil"
    } else {
        "aucune"
    };
    let mut answer = json!({"nature":kind,"caracteres":s.answer.encode_utf16().count(),"sources":s.sources.len(),
        "solutionsVerifiees":s.cited.len(),"ticketsDistincts":s.cited.iter().collect::<BTreeSet<_>>().len(),
        "documentsCites":s.documents,"syntheseTentee":s.tried,"syntheseVerifiee":s.verified,
        "sansSolutionDocumentee":!skip&&!s.failed&&s.sources.is_empty()&&!s.sheet});
    if texts && q["confidentiel"] != true {
        answer["texte"] = json!(mask(&s.answer));
        answer["extraits"]=json!(s.sources.iter().take(12).map(|src|{
            let mut size=0;
            let part=text(src,"excerpt").chars().take_while(|c|{size+=c.len_utf16();size<=400}).collect::<String>();
            json!({"cle":src["key"],"libelle":mask(text(src,"title")),"texte":mask(&part),"solution":src["verifiedSolution"]==true})
        }).collect::<Vec<_>>());
    }
    view["verdict"] = json!(verdict);
    view["dureeS"] = json!((s.seconds * 100.).round_ties_even() / 100.);
    view["criteres"] = json!(criteria);
    view["ignoree"] = json!(s.skipped);
    if s.failed {
        view["erreur"] =
            json!({"type":"generation","message":"La génération locale n’a pas abouti."});
    }
    let tickets = list(&q["attendu"]["ticketsCites"]);
    view["ticketAttendu"] = json!(
        (!skip && !tickets.is_empty())
            .then(|| s.cited.iter().any(|id| tickets.contains(&id.as_str())))
    );
    view["lectureGlpi"] = json!(q["lectureGlpi"].as_str().unwrap_or("facultative"));
    view["bilanGlpi"] = json!("hors-ligne");
    view["familleRecherche"] = json!(family(q));
    view["reponse"] = answer;
    view["generations"] = json!(s.generations);
    view["parcours"] = json!({"provenance":if s.sheet{"fiche"}else if s.documents>0{"documents"}else if !s.cited.is_empty(){"tickets"}else{"aucune"}});
    if let Some(item) = mark {
        view["examen"] = item;
    }
    view
}

fn totals(rows: &[Value], exam: bool) -> Value {
    let tally = |name: &str| rows.iter().filter(|r| r["verdict"] == name).count();
    let ratio = |n: usize, d: usize| {
        (d > 0).then(|| (1000. * n as f64 / d as f64).round_ties_even() / 1000.)
    };
    let hits = rows.iter().filter(|r| r["ticketAttendu"] == true).count();
    let wanted = rows
        .iter()
        .filter(|r| r["ticketAttendu"].is_boolean())
        .count();
    let mut categories = BTreeMap::new();
    let mut durations = vec![];
    let mut total = 0.;
    for row in rows {
        let name = match text(row, "categorie") {
            "" => "sans catégorie",
            s => s,
        };
        let counters = categories.entry(name).or_insert([0usize; 4]);
        counters[0] += 1;
        let seconds = row["dureeS"].as_f64().unwrap_or_default();
        total += seconds;
        match text(row, "verdict") {
            "ignoree" => continue,
            "erreur" => {
                counters[3] += 1;
                continue;
            }
            "reussie" => counters[1] += 1,
            "echouee" => counters[2] += 1,
            _ => (),
        }
        durations.push(seconds);
    }
    let categories = categories
        .into_iter()
        .map(|(name, [n, y, f, e])| {
            (
                name,
                json!({"questions":n,"reussies":y,"echouees":f,"erreurs":e}),
            )
        })
        .collect::<BTreeMap<_, _>>();
    durations.sort_by(f64::total_cmp);
    let rank = |percent: usize| {
        (durations.len() * percent)
            .div_ceil(100)
            .checked_sub(1)
            .map_or(0., |i| durations[i])
    };
    let mut v = json!({"questions":rows.len(),"reussies":tally("reussie"),"echouees":tally("echouee"),"erreurs":tally("erreur"),
        "observees":tally("observee"),"ignorees":tally("ignoree"),"tauxReussite":ratio(tally("reussie"),tally("reussie")+tally("echouee")),
        "dureeMedianeS":rank(50),"dureeP90S":rank(90),"dureeTotaleS":(total*10.).round_ties_even()/10.,
        "sansSolutionDocumentee":rows.iter().filter(|r|r["reponse"]["sansSolutionDocumentee"]==true).count(),
        "ticketsAttendus":wanted,"ticketsAttendusTrouves":hits,"tauxTicketAttendu":ratio(hits,wanted),"parCategorie":categories});
    if exam {
        let marks = rows
            .iter()
            .filter_map(|r| r.get("examen").cloned())
            .collect::<Vec<_>>();
        v["examen"] = paper::totals(&marks);
    }
    v
}

pub(super) fn report(r: &Run, scope: &Scope, stable: bool) -> Local<Value> {
    use std::fmt::Write as _;
    let p = &r.plan;
    let exam = p
        .set
        .paper
        .as_ref()
        .is_some_and(|paper| paper.setting.is_some());
    let totals = totals(&r.rows, exam);
    let picked = p
        .order
        .iter()
        .map(|&i| &p.set.questions[i])
        .collect::<Vec<_>>();
    let hash = crate::hash(serde_json::to_vec(&picked).map_err(|_| team::IO)?);
    let mut report = json!({
        "format":"glpi-aipilot-banc/1","numeroEssai":r.id,"jeu":p.set.name,"debut":p.started,"fin":now_iso(),
        "source":"Bibliothèque locale","empreinteJeu":hash,"sourcesStables":stable,"empreinteSources":stable.then_some(&p.stamp),
        "installation":crate::hash(&scope.home),"profil":p.role,"application":env!("CARGO_PKG_VERSION"),"commit":option_env!("GLPI_SOURCE_COMMIT").unwrap_or(""),
        "varianteRecherche":p.trial,"niveau":p.level,"nombreQuestions":p.order.len(),"fichesIntegrees":p.sheets,"documents":p.documents,
        "raisonnement":p.engine.reasoning,"rechercheSeule":p.engine.model.is_none(),"textesInclus":p.texts,
        "complet":r.rows.len()==p.order.len(),"rechercheParLeSens":"recherche lexicale locale",
        "reclassement":if p.rerank{"demandé, indisponible sur ce poste"}else{"non demandé"},
        "modeleInstalle":p.engine.model.is_some(),"modele":p.engine.label(),"modeleId":p.engine.model.as_deref().unwrap_or("aucun"),
        "reglageMoteur":p.engine.tuning_label(),"moteurDemande":"processus court",
        "generation":"Paramètres de rédaction locale des fiches","reglesChat":"aucun historique",
        "poste":format!("{} · {} processeurs logiques",std::env::consts::ARCH,std::thread::available_parallelism().map_or(1,|n|n.get())),
    });
    report["questions"] = json!(r.rows);
    report["totaux"] = totals.clone();
    let report = serde_json::to_string_pretty(&report).map_err(|_| team::IO)?;
    let mut md = String::from("# Banc d’essai de l’assistant\n\n");
    writeln!(
        md,
        "{} questions, {} réussies, {} échouées, {} erreurs et {} ignorées.\n",
        totals["questions"],
        totals["reussies"],
        totals["echouees"],
        totals["erreurs"],
        totals["ignorees"]
    )
    .map_err(|_| team::IO)?;
    for v in &r.rows {
        writeln!(
            md,
            "- {} · {} · {} s",
            text(v, "id"),
            text(v, "verdict"),
            v["dureeS"]
        )
        .map_err(|_| team::IO)?;
    }
    Ok(json!({"folder":r.folder,"report":report,"markdown":md,"totals":totals}))
}
