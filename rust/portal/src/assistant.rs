//! Local advice has a text-only output. No browser, form handles or action
//! callbacks are accessible to the model. Questions stay in process memory.
use glpi_pilot::{
    models::{local, weights},
    sheets,
};
use std::{
    path::PathBuf,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
    thread::{self, JoinHandle},
};

fn pack() -> Result<PathBuf, &'static str> {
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
pub fn inventory() -> String {
    let models = pack()
        .and_then(|p| weights::installation(&p))
        .map_or_else(str::to_owned, |s| {
            format!(
                "Modèles détectés • {}\r\nSélection • {}\r\nIncomplets • {}",
                s.installed.join(", "),
                s.selected_id,
                s.incomplete.join(", ")
            )
        });
    format!(
        "{} fiches de dépannage • recherche locale\r\n{models}\r\n\r\nLa génération vérifie chaque fichier avant démarrage. Seules votre question et la fiche source sont transmises au moteur local. Aucun envoi vers GLPI.",
        sheets::all().len()
    )
}

#[derive(Default)]
pub struct Assistant {
    turns: Vec<String>,
    question: String,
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
    pub fn ask(&mut self, text: &str, generate: bool) -> Result<(), &'static str> {
        if self.busy() {
            return Err("Une question est déjà en cours.");
        }
        let text = text.trim();
        if text.is_empty() || text.chars().count() > local::LIMIT || text.contains('\0') {
            return Err("Saisissez une question de 1 à 600 caractères.");
        }
        if self.question != text {
            self.question = text.to_owned();
            self.tried.clear();
        }
        if generate {
            let path = pack()?;
            let stop = Arc::new(AtomicBool::new(false));
            let ready = Arc::new(AtomicBool::new(false));
            let cancel = Arc::clone(&stop);
            let started = Arc::clone(&ready);
            let q = text.to_owned();
            let handle = thread::Builder::new()
                .spawn(move || {
                    let inv = weights::installation(&path)?;
                    let id = if inv.selected_installed {
                        &inv.selected_id
                    } else if let [id] = inv.installed.as_slice() {
                        id
                    } else {
                        return Err("Installez ou sélectionnez un modèle complet dans Relais.");
                    };
                    crate::process::ask(&path, Some(id), &q, &cancel, &started)
                })
                .map_err(|_| "Génération indisponible.")?;
            self.worker = Some(Worker {
                stop,
                ready,
                handle: Some(handle),
            });
        } else {
            let hits = sheets::suggestions_after(sheets::all(), text, None, &self.tried);
            let Some(hit) = hits.first() else {
                self.tried.clear();
                return Err("Pas d’autre fiche adaptée. Reformulez la question.");
            };
            self.tried.push(&hit.sheet.key);
            self.add(format!("Fiche • {}\n{}", hit.sheet.title, hit.sheet.answer));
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
    fn offline_answer_and_reset() {
        let mut a = super::Assistant::default();
        assert!(a.ask(" ", false).is_err());
        a.ask("Mon clavier est en QWERTY.", false).unwrap();
        assert!(a.show().contains("Espace"));
        assert!(!a.busy());
        assert!(a.ask(&"x".repeat(601), true).is_err());
    }
}
