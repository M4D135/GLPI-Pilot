//! The workstation's evaluation bench, kept separate from simulation and chat.
//! A run owns a frozen question selection. Only a checked completion advances it.
use super::*;
use crate::{
    guides::Hub,
    library::{
        Library,
        paper::{self, Paper},
    },
};
use std::sync::{
    Arc,
    atomic::{AtomicBool, Ordering},
};
mod host;
mod judge;
mod reader;
#[cfg(test)]
mod tests;

const DENIED: &str = "Cette opération nécessite le profil Technicien ou Administrateur.";
const LOST: &str = "Ce passage du banc d’essai n’est plus actif. Relancez-le.";
const CHANGED: &str =
    "La session ou le profil a changé. Relancez le passage dans le périmètre voulu.";
const MISSING: &str = "Le fichier de questions est introuvable ou dépasse 1 Mio.";
const EMPTY: &str = "La bibliothèque locale ne contient aucun ticket de l’installation GLPI en cours ni document actif. Collectez ses fiches ou importez des documents.";
const NOT_READY: &str = "Aucun rapport du banc d’essai n’est disponible. Lancez un passage.";
const BUSY: &str = "Une question du banc est déjà en cours.";
const STOP: &str = glpi_pilot::models::local::CANCELLED;

fn allowed(role: Role) -> Local<()> {
    if role == Role::User {
        Err(DENIED)
    } else {
        Ok(())
    }
}
fn text<'a>(v: &'a Value, k: &str) -> &'a str {
    v[k].as_str().unwrap_or("").trim()
}

struct Set {
    name: String,
    questions: Vec<Value>,
    paper: Option<Paper>,
}
impl Set {
    fn view(&self) -> Value {
        let questions: Vec<_> = self
            .questions
            .iter()
            .map(|q| {
                let mut shown = judge::label(q);
                shown["attendu"] = json!(q["attendu"].is_object());
                shown
            })
            .collect();
        json!({"cancelled":false,"isolated":false,"name":self.name,"count":questions.len(),"questions":questions})
    }
}
#[derive(Default)]
pub(super) struct State {
    selected: Option<Arc<Set>>,
    run: Option<Run>,
    last: Option<(u64, Vec<u8>)>,
    pending: Option<host::Job>,
}

struct Plan {
    set: Arc<Set>,
    order: Vec<usize>,
    epoch: u64,
    role: Role,
    engine: reader::Engine,
    trial: &'static str,
    level: &'static str,
    sheets: bool,
    documents: bool,
    texts: bool,
    rerank: bool,
    short: bool,
    started: String,
    stamp: String,
}
struct Run {
    id: String,
    folder: PathBuf,
    plan: Arc<Plan>,
    rows: Vec<Value>,
    conversation: Option<String>,
}
struct Turn {
    run: String,
    index: usize,
    number: usize,
    plan: Arc<Plan>,
    previous: Option<String>,
}
struct Output {
    run: String,
    index: usize,
    view: Value,
    private: Value,
    conversation: Option<String>,
}
struct Sources {
    db: Library,
    guides: Option<Hub>,
}
impl Sources {
    fn open(scope: &Scope, documents: bool) -> Local<Self> {
        allowed(scope.role)?;
        let db = Library::open(&scope.base, scope.home.trim_end_matches('/'), scope.role)?;
        let guides = documents
            .then(|| Hub::open(&scope.base, &scope.home, scope.role))
            .transpose()?;
        Ok(Self { db, guides })
    }
    fn stamp(&self, sheets: bool) -> Local<String> {
        Ok(crate::hash(format!(
            "{}|{:?}|{}|{}",
            self.db.bench_stamp()?,
            self.guides.as_ref().map(Hub::revision),
            sheets,
            env!("CARGO_PKG_VERSION")
        )))
    }
}
fn now_iso() -> String {
    chrono::DateTime::from_timestamp(workspace::automation::now(), 0)
        .map(|d| d.to_rfc3339())
        .unwrap_or_default()
}
impl State {
    pub(super) fn running(&self) -> bool {
        self.run.is_some()
    }
    fn install(&mut self, set: Set) -> Value {
        let view = set.view();
        self.selected = Some(Arc::new(set));
        view
    }
    pub(super) fn load(&mut self, name: &str, raw: &[u8], replay: bool) -> Local<Value> {
        if name.to_ascii_lowercase().ends_with(".zip") {
            if crate::hash(raw)
                == "538848c87672c3fa1787bf9cf3e3f28411205ad865af68e6c30bb461ef16c11e"
            {
                return Err(
                    "Les 144 exercices nécessitent une bibliothèque fictive isolée, indisponible sur ce poste.",
                );
            }
            return Err(
                "Archive non reconnue. Choisissez le ZIP intact des 144 exercices fictifs.",
            );
        }
        let v: Value = crate::analytics::parse(raw, 1024 * 1024)
            .map_err(|_| "Le fichier de questions n’est pas un JSON valide.")?;
        if v["format"] != "glpi-aipilot-banc-questions/1" {
            return Err("Le fichier doit déclarer \"format\": \"glpi-aipilot-banc-questions/1\".");
        }
        let mut questions = v["questions"]
            .as_array()
            .filter(|v| !v.is_empty())
            .ok_or("Le fichier ne contient aucune question.")?
            .clone();
        if questions.len() > 200 {
            return Err("Le banc accepte 200 questions au plus par fichier.");
        }
        bench::validate_set(raw)?;
        if replay {
            for (i, q) in questions.iter_mut().enumerate() {
                q["id"] = json!(format!("cas-{:03}", i + 1));
                q["categorie"] = json!("");
                q["confidentiel"] = json!(true);
            }
        }
        Ok(self.install(Set {
            name: name.into(),
            questions,
            paper: None,
        }))
    }
    fn generate(
        &mut self,
        db: &Library,
        exam: bool,
        a: &Value,
        role: impl Fn() -> Role,
    ) -> Local<Value> {
        let setting = exam.then(|| demo::banc::exam_settings(a)).transpose()?;
        let paper=db.paper(setting,role).map_err(|e|match e{
            paper::EMPTY if exam=>"La bibliothèque locale ne contient pas encore de ticket résolu avec une solution assez détaillée pour préparer un examen. Collectez d’abord les fiches détaillées.",
            paper::EMPTY=>"La bibliothèque locale de cette installation ne contient aucun ticket résolu ou clos avec une solution confirmée. Collectez d’abord les fiches détaillées.",
            _=>e
        })?;
        let name = setting.map_or_else(
            || "Historique de la bibliothèque".to_string(),
            |(_, n)| format!("Examen {n} sur des tickets résolus"),
        );
        let questions = paper
            .items
            .iter()
            .map(|item| {
                json!({
                    "id":item.id,"question":item.question,"confidentiel":true,
                    "categorie":if exam{"examen"}else{"historique"},
                    "attendu":if exam{json!({})}else{json!({"ticketsCites":[item.source]})}
                })
            })
            .collect();
        Ok(self.install(Set {
            name,
            questions,
            paper: Some(paper),
        }))
    }
    fn start(
        &mut self,
        scope: &Scope,
        rev: u64,
        a: &Value,
        check: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        allowed(scope.role)?;
        check()?;
        if a["calibration"] == true {
            return Err("La calibration fictive n’est pas disponible pour ce moteur.");
        }
        let set = self
            .selected
            .as_ref()
            .ok_or("Chargez d’abord des questions.")?;
        if self.running() {
            return Err("Un passage du banc est déjà ouvert.");
        }
        let order:Vec<usize>=match a.get("caseIndex"){
            Some(v)=>vec![v.as_u64().and_then(|n|usize::try_from(n).ok()).filter(|&i|set.questions.get(i).is_some_and(|q|q["enchaine"]!=true)).ok_or("Choisissez une question autonome. Les suites conservent leur contexte dans le jeu complet.")?],
            None=>(0..set.questions.len()).collect(),
        };
        match text(a, "source") {
            "" | "live" => {
                return Err("Passez en direct sur GLPI avant de lancer le banc d’essai.");
            }
            "cache" => (),
            _ => return Err("Source du banc d’essai inconnue."),
        }
        let documents = a["documents"] != false;
        let sheets = a["sheets"] != false;
        let sources = Sources::open(scope, documents)?;
        if !sources.db.has_sources() && !sources.guides.as_ref().is_some_and(Hub::any_enabled) {
            return Err(EMPTY);
        }
        if let Some(paper) = &set.paper {
            paper.check(&sources.db)?;
        }
        let Some(engine) = reader::Engine::new(a)? else {
            return Ok(json!({"unavailable":true,"model":"aucun modèle installé"}));
        };
        let id = team::guid()?;
        let folder = scope.base.join("Relais").join("banc").join(&id);
        check()?;
        team::make_local(&folder)?;
        let plan = Plan {
            set: Arc::clone(set),
            order,
            role: scope.role,
            epoch: rev,
            engine,
            trial: match text(a, "varianteRecherche") {
                "wide" => "wide",
                "adaptive" => "adaptive",
                _ => "standard",
            },
            level: match text(a, "niveau") {
                "inedit" => "inedit",
                "reglage" => "reglage",
                "terrain" => "terrain",
                _ => "inconnu",
            },
            sheets,
            documents,
            texts: a["includeTexts"] == true,
            rerank: a["rerank"] == true,
            short: a["shortProcess"] == true,
            started: now_iso(),
            stamp: sources.stamp(sheets)?,
        };
        let v = json!({"runId":id,"total":plan.order.len(),"folder":folder,"model":plan.engine.label(),
            "tuning":plan.engine.tuning_label(),"shortProcess":plan.short,"source":"cache","rerank":plan.rerank});
        check()?;
        self.run = Some(Run {
            id,
            folder,
            plan: Arc::new(plan),
            rows: vec![],
            conversation: None,
        });
        Ok(v)
    }
    fn active(&self, a: &Value) -> Local<&Run> {
        self.run.as_ref().filter(|r| a["runId"] == r.id).ok_or(LOST)
    }
    fn prepare(&self, a: &Value, role: Role, rev: u64) -> Local<Option<Turn>> {
        allowed(role)?;
        let r = self.active(a)?;
        if self.pending.is_some() {
            return Err(BUSY);
        }
        if role != r.plan.role || rev != r.plan.epoch {
            return Err(CHANGED);
        }
        let index = r.rows.len();
        Ok(r.plan.order.get(index).map(|&number| Turn {
            run: r.id.clone(),
            index,
            number,
            plan: r.plan.clone(),
            previous: r.conversation.clone(),
        }))
    }
    fn done(&self, a: &Value) -> Local<Value> {
        let r = self.active(a)?;
        Ok(json!({"done":true,"index":r.rows.len(),"total":r.plan.order.len(),"row":null}))
    }
    fn commit(&mut self, out: Output, rev: u64, check: impl Fn() -> Local<()>) -> Local<Value> {
        check()?;
        let r = self
            .run
            .as_mut()
            .filter(|r| r.id == out.run && r.rows.len() == out.index && rev == r.plan.epoch)
            .ok_or(CHANGED)?;
        let sealed = workspace::sealed(&out.private)?;
        let file = r.folder.join(format!("{:03}-PRIVE.dpapi", out.index + 1));
        team::write_checked(&file, &sealed, false, &check)?;
        check()?;
        r.conversation = out.conversation;
        r.rows.push(out.view);
        let index = r.rows.len();
        let total = r.plan.order.len();
        Ok(json!({"done":index==total,"index":index,"total":total,"row":r.rows.last()}))
    }
    fn finish(
        &mut self,
        scope: &Scope,
        rev: u64,
        a: &Value,
        check: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        allowed(scope.role)?;
        let r = self.active(a)?;
        if self.pending.is_some() {
            return Err(BUSY);
        }
        if r.plan.role != scope.role {
            return Err(CHANGED);
        }
        check()?;
        let stable = rev == r.plan.epoch
            && Sources::open(scope, r.plan.documents)
                .and_then(|s| s.stamp(r.plan.sheets))
                .is_ok_and(|s| s == r.plan.stamp);
        let result = judge::report(r, scope, stable)?;
        let bytes = result["report"].as_str().ok_or(team::IO)?.as_bytes();
        let md = result["markdown"].as_str().ok_or(team::IO)?;
        // Fixed names inside a freshly created run directory, never a path from WebView.
        team::write_checked(
            &r.folder.join("rapport-a-transmettre.md"),
            md.as_bytes(),
            true,
            &check,
        )?;
        team::write_checked(
            &r.folder.join("rapport-a-transmettre.json"),
            bytes,
            true,
            &check,
        )?;
        check()?;
        self.last = Some((rev, bytes.to_owned()));
        self.run = None;
        Ok(result)
    }
    fn report(&self, rev: u64) -> Local<&[u8]> {
        let (version, raw) = self.last.as_ref().ok_or(NOT_READY)?;
        if *version != rev {
            return Err(CHANGED);
        }
        Ok(raw)
    }
}
