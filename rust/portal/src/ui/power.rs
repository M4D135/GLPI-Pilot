//! The STA owns the awake period and is the only writer of its state.
//! The short-lived CPU worker keeps no resident engine between questions.
use super::*;
use glpi_pilot::{models::local, sheets};
use std::sync::{
    Arc,
    atomic::{AtomicBool, Ordering},
};
use std::thread::JoinHandle;

pub(super) const ACTIONS: &[&str] = &[
    "Relais • mettre en veille",
    "Relais • reprendre",
    "Relais • préparer les fiches et le modèle",
];
const DEMO: &str = "Quittez la démonstration pour décharger les moteurs du poste.";
const ASLEEP: &str =
    "Relais en veille. Reprenez le moteur ou posez une question pour le réveiller.";
const READY: &str = "Relais disponible à la demande. Aucun moteur résident.";
const PREPARING: &str = "Préparation des fiches et vérification locale des fichiers…";
const ERROR: &str = "Préparation interrompue.";
type Local<T> = std::result::Result<T, &'static str>;

#[derive(Default)]
pub(super) struct Power {
    period: Arc<AtomicBool>,
    warm: Option<Warm>,
}
struct Warm {
    cancel: Arc<AtomicBool>,
    job: Option<JoinHandle<Local<String>>>,
}
impl Drop for Warm {
    fn drop(&mut self) {
        self.cancel.store(true, Ordering::Release);
        if let Some(h) = self.job.take() {
            let _ = h.join();
        }
    }
}
impl Power {
    pub(super) fn sleeping(&self) -> bool {
        self.period.load(Ordering::Acquire)
    }
    pub(super) fn stop_warming(&mut self) {
        self.warm = None;
    }
    pub(super) fn unload(
        &mut self,
        demo: bool,
        cancelled: bool,
        assistant: &mut Assistant,
    ) -> Local<()> {
        if demo {
            return Err(DEMO);
        }
        if cancelled {
            return Err(local::CANCELLED);
        }
        self.period.store(true, Ordering::Release);
        self.stop_warming();
        // Cancel and join even when the child already wrote an answer.
        assistant.cancel();
        Ok(())
    }
    pub(super) fn resume(&mut self, demo: bool, locked: bool, cancelled: bool) -> Local<()> {
        if cancelled {
            return Err(local::CANCELLED);
        }
        if self.sleeping() && !demo && !locked {
            self.period = Arc::default()
        }
        Ok(())
    }
    pub(super) fn request(&mut self, demo: bool) -> Local<()> {
        if policy::blocked() {
            return Err(PROFILE);
        }
        self.resume(demo, false, false)?;
        if self.sleeping() {
            return Err(ASLEEP);
        }
        self.stop_warming();
        Ok(())
    }
    pub(super) fn preparing(&self) -> bool {
        self.warm.is_some()
    }
    pub(super) fn warm(&mut self) -> Local<()> {
        if self.sleeping() {
            return Err(ASLEEP);
        }
        if self.warm.is_some() {
            return Ok(());
        }
        let period = self.period.clone();
        let cancel = Arc::<AtomicBool>::default();
        let stop = cancel.clone();
        let job=std::thread::Builder::new().spawn(move||{
            let cancelled=||period.load(Ordering::Acquire)||stop.load(Ordering::Acquire);
            let count=sheets::all().len();
            if cancelled(){return Err(local::CANCELLED)}
            let Ok(path)=crate::assistant::pack() else{
                return Ok(format!("{count} fiches disponibles. Pack local absent."))
            };
            let (path,id)=crate::workspace::model::resolve(&path)?;
            local::preload(&path,&id,&cancelled)?;
            if cancelled(){return Err(local::CANCELLED)}
            Ok(format!("{count} fiches disponibles. Moteur et poids vérifiés • {id}. Nouveau contrôle avant chaque réponse."))
        }).map_err(|_|ERROR)?;
        self.warm = Some(Warm {
            cancel,
            job: Some(job),
        });
        Ok(())
    }
    pub(super) fn poll(&mut self) -> Option<Local<String>> {
        if !self.warm.as_ref()?.job.as_ref()?.is_finished() {
            return None;
        }
        let result = self.warm.take()?.job.take()?.join().unwrap_or(Err(ERROR));
        (!self.sleeping()).then_some(result)
    }
}
impl App {
    pub(super) fn power_command(&mut self, cmd: usize, op: usize) {
        let win = &self.win;
        let label = match op {
            52 => "Mettre en veille",
            53 => "Reprendre",
            _ => "Préparer",
        };
        win.set(PRIMARY, label);
        let state = if self.power.sleeping() {
            ASLEEP
        } else if self.power.warm.is_some() {
            PREPARING
        } else {
            READY
        };
        let message = if policy::blocked() {
            PROFILE
        } else if cmd != PRIMARY {
            state
        } else if op == 53 {
            match self.power.resume(self.check, false, false) {
                Ok(()) if self.power.sleeping() => ASLEEP,
                Ok(()) => READY,
                Err(e) => e,
            }
        } else if self.guide_pending()
            || self.files.pending()
            || self.sync_job.is_some()
            || self.ocr.is_some()
        {
            "Terminez l’opération en cours avant de changer l’état de Relais."
        } else if op == 52 {
            self.power
                .unload(self.check, false, &mut self.assistant)
                .err()
                .unwrap_or(ASLEEP)
        } else if self.assistant.busy() {
            "Une question est en cours."
        } else {
            self.power.warm().err().unwrap_or(PREPARING)
        };
        win.set(OUTPUT, message);
        win.status(message);
    }
    pub(super) fn power_tick(&mut self) {
        if let Some(result) = self.power.poll()
            && self.win.selected(PANEL) == ASSIST
            && self.win.selected(OPTION) == 54
            && !policy::blocked()
        {
            let message = result.as_deref().unwrap_or_else(|e| *e);
            self.win.set(OUTPUT, message);
            self.win.status(message);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn power_periods_match_pinned_handlers() {
        let mut p = Power::default();
        let mut assistant = Assistant::default();
        let cases: Vec<serde_json::Value> =
            serde_json::from_str(include_str!("../../../parity/power.json")).unwrap();
        assert_eq!(cases.len(), 21);
        for case in cases {
            let old = p.period.clone();
            let flag = |name: &str| case[name].as_bool().unwrap();
            let result = match case["action"].as_str().unwrap() {
                "relais.agent.unload" => p.unload(flag("demo"), flag("cancelled"), &mut assistant),
                "relais.agent.status" => Ok(()),
                "relais.warm" => {
                    assert_eq!(p.warm(), Err(ASLEEP));
                    assert!(p.warm.is_none());
                    Ok(())
                }
                "relais.agent.resume" => p.resume(flag("demo"), flag("locked"), flag("cancelled")),
                _ => p.request(flag("demo")),
            };
            let answer = match result {
                Err(local::CANCELLED) => "cancel",
                Err(e) => e,
                Ok(()) => "ok",
            };
            assert_eq!(case["result"], answer, "{case}");
            assert_eq!(p.sleeping(), flag("sleeping"), "{case}");
            assert_eq!(old.load(Ordering::Acquire), flag("stopped"), "{case}");
            assert_eq!(!Arc::ptr_eq(&old, &p.period), flag("renewed"), "{case}");
        }
    }
    #[test]
    fn power_late_reply_is_discarded_on_stop() {
        let mut p = Power::default();
        let old = p.period.clone();
        let job = std::thread::spawn(move || {
            while !old.load(Ordering::Acquire) {
                std::thread::yield_now()
            }
            Ok("late".into())
        });
        p.warm = Some(Warm {
            cancel: Arc::default(),
            job: Some(job),
        });
        p.unload(false, false, &mut Assistant::default()).unwrap();
        p.resume(false, false, false).unwrap();
        assert!(p.poll().is_none());
        assert!(!p.sleeping());
    }
    #[test]
    fn power_check_cancel_does_not_restore_sleep() {
        let mut p = Power::default();
        p.warm().unwrap();
        p.stop_warming();
        assert!(p.poll().is_none());
        assert!(!p.sleeping());
    }
}
