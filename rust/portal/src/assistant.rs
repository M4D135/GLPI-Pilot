//! Local advice has a text-only output. No browser, form handles or action
//! callbacks are accessible to the model. Questions stay in process memory.
use crate::guidance::{self, Dialogue};
use glpi_pilot::permissions::Role;
use glpi_pilot::{models::local, sheets};
use std::{
    path::PathBuf,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
    thread::JoinHandle,
};

pub(crate) fn pack() -> Result<PathBuf, &'static str> {
    use std::path::{Component, Prefix};
    let exe = std::env::current_exe().map_err(|_| "Emplacement du client inconnu.")?;
    if !matches!(exe.components().next(),Some(Component::Prefix(p)) if matches!(p.kind(), Prefix::Disk(_)|Prefix::VerbatimDisk(_)))
    {
        return Err("Le moteur doit être sur un disque local.");
    }
    for dir in [
        exe.with_file_name("Relais"),
        exe.with_file_name("wad").join("relais"),
    ] {
        if dir.is_dir() {
            return Ok(dir);
        }
    }
    Err("Pack Relais absent. Les fiches restent disponibles hors ligne.")
}

#[cfg(windows)]
pub fn answer_ticket(
    question: &str,
    title: &str,
    solution: &str,
    cancelled: impl Fn() -> bool,
) -> Result<String, &'static str> {
    let root = pack()?;
    let (root, id) = crate::workspace::model::resolve(&root)?;
    let (model, answer, _, ()) =
        crate::ui::cuda::generate(&AtomicBool::new(false), cancelled, |pipe, stop| {
            local::prepare_ticket(&root, &id, pipe, stop, question, title, solution)
        })?;
    Ok(format!("Proposition à vérifier • {model}\r\n{answer}"))
}

#[cfg(windows)]
pub fn answer_guide(
    question: &str,
    hit: &crate::guides::Hit,
    cancelled: impl Fn() -> bool,
) -> Result<String, &'static str> {
    let root = pack()?;
    let (root, id) = crate::workspace::model::resolve(&root)?;
    let (model, answer, _, ()) =
        crate::ui::cuda::generate(&AtomicBool::new(false), cancelled, |pipe, stop| {
            local::prepare_guide(&root, &id, pipe, stop, question, &hit.title, &hit.text)
        })?;
    Ok(format!(
        "Proposition locale à vérifier • {model}\r\n{answer}\r\n\r\nExtrait original\r\n{}",
        hit.display()
    ))
}
#[cfg(windows)]
pub fn assist_copy(
    question: &str,
    outline: Option<&str>,
    cancelled: impl Fn() -> bool,
) -> Result<String, &'static str> {
    let root = pack()?;
    let (root, id) = crate::workspace::model::resolve(&root)?;
    let (_, answer, _, ()) =
        crate::ui::cuda::generate(&AtomicBool::new(false), cancelled, |pipe, stop| {
            local::prepare_copy(&root, &id, pipe, stop, question, outline)
        })?;
    Ok(answer)
}
pub fn inventory() -> String {
    let models = pack()
        .and_then(|p| {
            #[cfg(windows)]
            {
                crate::workspace::model::inventory(&crate::ui::model_base()?, Some(&p))
            }
            #[cfg(not(windows))]
            {
                glpi_pilot::models::weights::installation(&p)
            }
        })
        .map_or_else(str::to_owned, |s| {
            #[cfg(windows)]
            let id = crate::workspace::model::effective(&s).unwrap_or_else(str::to_owned);
            #[cfg(not(windows))]
            let id = s.selected_id;
            format!(
                "Modèles détectés • {}\r\nSélection • {}\r\nIncomplets • {}",
                s.installed.join(", "),
                id,
                s.incomplete.join(", ")
            )
        });
    format!(
        "{} fiches de dépannage • recherche locale\r\n{models}\r\n\r\nLa génération vérifie chaque fichier avant démarrage. Le moteur local reçoit votre question et la fiche de dépannage ou la solution publique choisie. Dans le volet Guides, il reçoit uniquement la question et l’extrait confirmé. Pour les copies, seuls la consigne, les titres de colonnes et le nombre de lignes sont utiles. Le chat sur fiche utilise le contexte commun du site et le profil actif uniquement. Aucun envoi vers GLPI.",
        sheets::all().len()
    )
}

#[derive(Default)]
pub struct Assistant {
    turns: Vec<String>,
    instruction: Option<String>,
    question: String,
    dialog: Dialogue,
    audience: Role,
    tried: Vec<&'static str>,
    worker: Option<Worker>,
}
struct Worker {
    stop: Arc<AtomicBool>,
    ready: Arc<AtomicBool>,
    handle: Option<JoinHandle<Result<local::Answer, &'static str>>>,
}
impl Drop for Worker {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
        if let Some(h) = self.handle.take() {
            let _ = h.join();
        }
    }
}
impl Assistant {
    pub fn busy(&self) -> bool {
        self.worker.is_some()
    }
    pub fn started(&self) -> bool {
        self.worker
            .as_ref()
            .is_some_and(|w| w.ready.load(Ordering::Acquire))
    }
    pub fn instruction(&self) -> Option<&str> {
        self.instruction.as_deref()
    }
    pub fn last_reply(&self) -> Option<&str> {
        self.turns.last()?.strip_prefix(&format!(
            "Vous • {}\r\n\r\n",
            self.question.replace("\r\n", "\n").replace('\n', "\r\n")
        ))
    }
    pub fn show(&self) -> String {
        if self.turns.is_empty() {
            return inventory();
        }
        self.turns
            .iter()
            .rev()
            .cloned()
            .collect::<Vec<_>>()
            .join("\r\n\r\n─────────────\r\n\r\n")
    }
    fn add(&mut self, reply: String) {
        if self.turns.len() >= 12 {
            self.turns.remove(0);
        }
        let text = format!("Vous • {}\n\n{reply}", self.question);
        self.turns
            .push(text.replace("\r\n", "\n").replace('\n', "\r\n"));
    }
    pub fn sensitive(&self) -> bool {
        self.dialog.private()
    }
    pub fn ask(
        &mut self,
        text: &str,
        generate: bool,
        written: bool,
        role: Role,
        words: Option<&crate::vocabulary::Vocabulary>,
    ) -> Result<(), &'static str> {
        self.ask_with_site(text, generate, written, role, words, None)
    }
    pub fn ask_with_site(
        &mut self,
        text: &str,
        generate: bool,
        written: bool,
        role: Role,
        words: Option<&crate::vocabulary::Vocabulary>,
        site: Option<(PathBuf, String)>,
    ) -> Result<(), &'static str> {
        #[cfg(not(windows))]
        let _ = site;
        if self.busy() {
            return Err("Une question est déjà en cours.");
        }
        let text = text.trim();
        if (!written && text.is_empty())
            || text.chars().count() > local::LIMIT
            || text.contains('\0')
        {
            return Err("Saisissez une question de 1 à 600 caractères.");
        }
        if role != self.audience {
            *self = Self::default();
        }
        self.audience = role;
        self.instruction = None;
        if let Some(reply) = self.dialog.first(text, role, written) {
            self.tried.clear();
            self.question = if self.sensitive() {
                guidance::HIDDEN.to_string()
            } else {
                guidance::WRITTEN.to_string()
            };
            self.add(reply);
            return Ok(());
        }
        if self.question != text || words.is_some() {
            self.question = text.to_owned();
            self.tried.clear();
        }
        if generate {
            #[cfg(not(windows))]
            return Err("Génération locale disponible sur Windows.");
            #[cfg(windows)]
            {
                // Read only after urgent or sensitive questions have been handled.
                let profile = site
                    .map(|(base, home)| crate::workspace::chat::active(&base, &home, role))
                    .transpose()?;
                let path = pack()?;
                let stop = Arc::new(AtomicBool::new(false));
                let ready = Arc::new(AtomicBool::new(false));
                let cancel = Arc::clone(&stop);
                let started = Arc::clone(&ready);
                let q = text.to_owned();
                let handle = std::thread::Builder::new()
                    .spawn(move || {
                        let (path, id) = crate::workspace::model::resolve(&path)?;
                        if let Some(p) = profile {
                            let (model, text, timings, sheet) = crate::ui::cuda::generate(
                                &started,
                                || cancel.load(Ordering::Acquire),
                                |pipe, check| {
                                    let mut req =
                                        local::prepare(&path, Some(&id), &q, pipe, check)?;
                                    p.enrich(&mut req.prompt)?;
                                    Ok(req)
                                },
                            )?;
                            Ok(local::Answer {
                                model,
                                text,
                                timings,
                                source: sheet.title.clone(),
                                original: &sheet.answer,
                            })
                        } else {
                            if crate::ui::cuda::requested() {
                                let (model, text, timings, sheet) = crate::ui::cuda::generate(
                                    &started,
                                    || cancel.load(Ordering::Acquire),
                                    |pipe, check| local::prepare(&path, Some(&id), &q, pipe, check),
                                )?;
                                Ok(local::Answer {
                                    model,
                                    text,
                                    timings,
                                    source: sheet.title.clone(),
                                    original: &sheet.answer,
                                })
                            } else {
                                crate::process::ask(&path, Some(&id), &q, &cancel, &started)
                            }
                        }
                    })
                    .map_err(|_| "Génération indisponible.")?;
                self.worker = Some(Worker {
                    stop,
                    ready,
                    handle: Some(handle),
                });
            }
        } else {
            let expanded = words.map(|v| v.expand(text));
            let hits = sheets::suggestions_after(
                sheets::all(),
                expanded.as_deref().unwrap_or(text),
                None,
                &self.tried,
            );
            let Some(hit) = hits.first() else {
                self.tried.clear();
                if role == Role::User {
                    let draft = self.dialog.first(text, role, true).expect("explicit draft");
                    self.question = guidance::HIDDEN.into();
                    self.add(draft);
                    return Ok(());
                }
                return Err("Pas d’autre fiche adaptée. Reformulez la question.");
            };
            self.tried.push(&hit.sheet.key);
            if role == Role::User {
                self.instruction = Some(guidance::instruction(&hit.sheet.answer, role).into());
            }
            self.add(format!(
                "Fiche • {}\n{}",
                hit.sheet.title,
                guidance::instruction(&hit.sheet.answer, role)
            ));
        }
        Ok(())
    }
    pub fn poll(&mut self) -> Option<Result<(), &'static str>> {
        if !self.worker.as_ref()?.handle.as_ref()?.is_finished() {
            return None;
        }
        let mut job = self.worker.take()?;
        let answer = job
            .handle
            .take()?
            .join()
            .unwrap_or(Err("Moteur interrompu."));
        Some(answer.map(|a| {
            if self.audience == Role::User {
                self.instruction = Some(guidance::instruction(&a.text, self.audience).into());
                self.add(format!(
                    "Proposition à vérifier • {}\n{}\n\nSource • {}",
                    a.model,
                    guidance::instruction(&a.text, self.audience),
                    a.source
                ));
                return;
            }
            self.add(format!(
                "Proposition à vérifier • {}\n{}\n\nSource • {}\n{}",
                a.model, a.text, a.source, a.original
            ))
        }))
    }
    pub fn cancel(&mut self) {
        self.worker = None
    }
}
#[cfg(test)]
mod tests {
    #[test]
    fn first_warning_preempts_generation_and_survives_written_request() {
        use glpi_pilot::permissions::Role;
        let mut a = super::Assistant::default();
        let data: serde_json::Value =
            serde_json::from_str(include_str!("../../parity/alerts.json")).unwrap();
        let q = data["cold"]["question"].as_str().unwrap();
        for (index, role) in [Role::Tech, Role::User].into_iter().enumerate() {
            let alert = data["cold"]["warnings"][index].as_str().unwrap();
            a.ask(q, true, false, role, None).unwrap();
            assert!(a.sensitive() && !a.busy() && !a.started() && a.poll().is_none());
            assert!(a.show().contains(alert) && !a.show().contains(q));
            a.ask("", false, true, role, None).unwrap();
            let text = a.show();
            assert!(text.find(alert).unwrap() < text.find("brouillon local").unwrap());
            assert!(!text.contains(q));
            if role == Role::User {
                assert!(!text.contains("Alerte de sécurité."))
            }
        }
    }
    #[test]
    fn written_request_after_cancel_greeting_or_solved_and_first_published_step() {
        use glpi_pilot::permissions::Role::User;
        for q in ["", "Bonjour", "Ça marche", "Question reprise"] {
            let mut a = super::Assistant::default();
            a.cancel();
            a.ask(q, false, true, User, None).unwrap();
            assert!(a.show().contains("brouillon local") && !a.busy());
        }
        let mut a = super::Assistant::default();
        a.ask("Mon clavier est en QWERTY.", false, false, User, None)
            .unwrap();
        let reply = a.last_reply().unwrap();
        assert!(reply.contains("Espace") && !reply.starts_with("Vous •"));
        assert!(a.show().ends_with(reply));
        assert!(!a.busy());
    }
    #[test]
    fn offline_answer_and_reset() {
        let mut a = super::Assistant::default();
        assert!(
            a.ask(" ", false, false, glpi_pilot::permissions::Role::Tech, None)
                .is_err()
        );
        a.ask(
            "Mon clavier est en QWERTY.",
            false,
            false,
            glpi_pilot::permissions::Role::Tech,
            None,
        )
        .unwrap();
        assert!(a.show().contains("Espace"));
        assert!(!a.busy());
        assert!(
            a.ask(
                &"x".repeat(601),
                true,
                false,
                glpi_pilot::permissions::Role::Tech,
                None
            )
            .is_err()
        );
    }
}

#[cfg(test)]
#[test]
fn original_requester_sheet_has_an_instruction_and_drops_it_before_an_alert() {
    let mut assistant = Assistant::default();
    assistant
        .ask("Mon clavier est en QWERTY.", false, false, Role::User, None)
        .unwrap();
    let first = assistant.instruction().unwrap();
    assert_eq!(first.lines().count(), 1);
    assert!(!first.contains("Fiche •"));
    assistant
        .ask("La batterie est gonflée.", true, false, Role::User, None)
        .unwrap();
    assert!(assistant.sensitive() && assistant.instruction().is_none() && !assistant.busy());
}
