//! Relais for a completed, scope-bound native collection. The active WebView
//! stays on its list. Do not copy a transcript into a different connection.
use super::*;
pub(in crate::ui) mod original;
use crate::{
    conversations::Entry,
    team::{self, Result},
};
use std::sync::{
    Arc,
    atomic::{AtomicBool, Ordering},
};
pub(in crate::ui) const OPS: &[&str] = &[
    "Relais • vérifier la session GLPI",
    "Relais • chercher des réponses sourcées",
    "Relais • rédiger depuis la solution…",
    "Relais • ouvrir une citation",
    "Relais • reprendre les sources interrompues",
    "Relais • oublier les citations de la session…",
    "Historique • vérifier le cache fourni…",
    "Historique • rechercher dans les titres du cache",
];
const EXPIRED: &str = "La conversation a expiré. Relancez la recherche.";
const MISSING: &str = "Cette source ne fait plus partie de la conversation.";
const EMPTY: &str =
    "Aucune solution publique unique exploitable. Affichez les passages de la recherche.";
const MAX_AGE: Duration = Duration::from_secs(600);
const SCOPE: &str = r#"(()=>{
if(document.readyState!=='complete'||document.querySelector('input[type=password],form[action*="login.php"]'))return null;
let nodes=[...document.querySelectorAll('select[name],input[name]')].filter(e=>/^(active_entity|entities_id|newprofile|profiles_id)$/.test(e.name)&&!e.closest('#itil-form,form[name="form"]'));
if(!nodes.length||nodes.length>100||nodes.some(e=>!/^[0-9]{1,32}$/.test(e.value)))return null;
return nodes.map(e=>[e.name,e.value]).sort();
})()"#;

pub(super) fn hint(op: usize) -> &'static str {
    match op {
        137 => {
            "Vérifier le cache fourni dans distribution, puis accepter ou refuser les titres de la session technique confirmée."
        }
        138 => "Extrait du titre à rechercher. Au plus 100 résultats du cache de cette session.",
        136 => {
            "Effacer les citations et la demande de reprise de la session vérifiée. Le relevé source reste disponible."
        }
        131 => {
            "Après une collecte terminée, vérifier le profil et l’entité de la page active. Toute conversation précédente sera fermée."
        }
        132 => {
            "Symptôme ; début ; fin (facultatifs). Recherche dans les titres, descriptions et échanges publics du relevé. Exemple • imprimante;2026-03-01;2026-03-31"
        }
        133 => {
            "Numéro cité ; question. La rédaction locale exige une solution publique unique sur un ticket résolu ou clos. Une seconde pression interrompt le calcul."
        }
        134 => {
            "Numéro de ticket cité dans la dernière réponse. L’ouverture quitte le relevé courant."
        }
        _ => {
            "Identifiant de la demande interrompue. Relire les extraits si le même relevé et le même profil sont encore actifs."
        }
    }
}
#[derive(Clone, PartialEq, Eq)]
struct Citation {
    id: u64,
    anchor: String,
    excerpt: String,
    event: String,
    date: String,
}
struct Turn {
    request: String,
    sequence: u64,
    created: Instant,
    sources: Vec<Citation>,
    interrupted: bool,
}
impl Turn {
    fn search(entries: &[Entry], sequence: u64, text: &str) -> Result<Self> {
        if text
            .split(';')
            .next()
            .is_none_or(|q| q.trim().chars().count() < 2)
        {
            return Err(hint(132));
        }
        let query = Query::parse(text, false, false)?;
        let mut sources = vec![];
        for e in entries {
            if e.limited || e.hidden != 0 {
                continue;
            }
            if let Some((event, date, text)) = query.citation(e) {
                sources.push(Citation {
                    id: e.id,
                    anchor: anchor(e),
                    excerpt: text.chars().take(500).collect(),
                    event: event.to_string(),
                    date: date.to_string(),
                });
                if sources.len() == 12 {
                    break;
                }
            }
        }
        if sources.is_empty() {
            return Err("Aucun passage confirmé pour cette recherche dans le relevé.");
        }
        Ok(Self {
            request: team::guid()?,
            sequence,
            created: Instant::now(),
            sources,
            interrupted: false,
        })
    }
    fn current<'a>(&self, entries: &'a [Entry], seq: u64, id: u64) -> Result<&'a Entry> {
        if self.sequence != seq || self.created.elapsed() > MAX_AGE {
            return Err(EXPIRED);
        }
        let c = self.sources.iter().find(|c| c.id == id).ok_or(MISSING)?;
        let mut matches = entries.iter().filter(|e| e.id == id);
        let e = matches.next().ok_or(MISSING)?;
        if e.limited || e.hidden != 0 || matches.next().is_some() || anchor(e) != c.anchor {
            return Err(MISSING);
        }
        Ok(e)
    }
    fn report(&self, entries: &[Entry], seq: u64) -> Result<String> {
        let mut lines = vec![format!(
            "Demande {} • extraits du relevé vérifié, 12 tickets au maximum",
            self.request
        )];
        for c in &self.sources {
            let e = self.current(entries, seq, c.id)?;
            lines.push(format!(
                "#{} • {} • {}\r\n{} • {} • {}",
                e.id, e.title, e.status, c.event, c.date, c.excerpt
            ));
        }
        Ok(lines.join("\r\n\r\n"))
    }
    fn recover(&mut self, entries: &[Entry], seq: u64, request: &str) -> Result<String> {
        if !self.interrupted || self.request != request {
            return Err(EXPIRED);
        }
        let result = self.report(entries, seq)?;
        self.interrupted = false;
        Ok(result)
    }
}
fn anchor(e: &Entry) -> String {
    crate::document::hash(format!(
        "{}\0{}\0{}\0{:?}",
        e.title, e.status, e.opened, e.body
    ))
}
struct Job {
    stop: Arc<AtomicBool>,
    handle: Option<std::thread::JoinHandle<Result<String>>>,
    id: u64,
}
impl Drop for Job {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release)
    }
}
struct PackJob {
    stop: Arc<AtomicBool>,
    task: Option<std::thread::JoinHandle<Result<crate::library::package::Offer>>>,
}
impl Drop for PackJob {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release)
    }
}
#[derive(Default)]
pub(super) struct Relay {
    pack: Option<PackJob>,
    cached: std::collections::BTreeMap<u64, String>,
    connected: Option<(u64, i64)>,
    turn: Option<Turn>,
    job: Option<Job>,
}

impl Relay {
    fn forget(
        &mut self,
        context: (u64, i64),
        confirm: impl FnOnce(usize) -> bool,
        check: impl FnOnce() -> Result<()>,
    ) -> Result<usize> {
        if self.job.is_some() || self.connected != Some(context) {
            return Err(INTERRUPT);
        }
        let count = self
            .turn
            .iter()
            .flat_map(|t| t.sources.iter().map(|c| c.id))
            .collect::<std::collections::BTreeSet<_>>()
            .len();
        if !confirm(count) {
            return Err("Effacement annulé.");
        }
        check()?;
        self.turn = None;
        Ok(count)
    }
}
impl Session {
    fn verify_relay(&self, b: &Browser) -> Result<()> {
        if !self.confirmed()
            || self.run.step() != Step::Done
            || policy::blocked()
            || self.role == Role::User
            || self.role != policy::profile().active()
            || self.revision.is_none()
            || self.revision != b.current()
        {
            return Err(INTERRUPT);
        }
        let scope = b.read_objects(SCOPE.into()).ok_or(INTERRUPT)?;
        if scope != serde_json::json!(self.scope)
            || self.revision != b.current()
            || policy::blocked()
            || self.role != policy::profile().active()
        {
            return Err(INTERRUPT);
        }
        Ok(())
    }
}
impl App {
    pub(super) fn live_question(&mut self, op: usize) -> Result<()> {
        let b = self.browser.as_ref().ok_or(INTERRUPT)?;
        self.agenda_source(b.site.home())?;
        let session = self.collection.as_mut().ok_or(INTERRUPT)?;
        let input = self.win.get(ENTRY);
        let raw = input.trim();
        if let Some(job) = &session.relay.pack {
            if op == 137 {
                job.stop.store(true, Ordering::Release);
                self.win.status("Arrêt demandé.");
                return Ok(());
            }
            return Err("Attendez la vérification du cache.");
        }
        if let Some(job) = session.relay.job.as_ref() {
            if op == 133 {
                job.stop.store(true, Ordering::Release);
                self.win.status("Arrêt demandé.");
                return Ok(());
            }
            return Err("Terminez ou interrompez la rédaction en cours.");
        }
        if let Err(e) = session.verify_relay(b) {
            session.relay = Relay::default();
            return Err(e);
        }
        let seq = session.sequence;
        let context = Some((seq, policy::generation()));
        if op == 131 {
            session.relay = Relay {
                connected: context,
                ..Default::default()
            };
            self.win.set(OUTPUT,&format!("{} • profil et entité vérifiés sur la page active.\r\n{} tickets dans le relevé de cette session.",b.site.home(),session.run.entries().len()));
            self.win.status("Session technique vérifiée.");
            return Ok(());
        }
        if session.relay.connected != context {
            return Err("Vérifiez d’abord la session avec Relais.");
        }
        if op == 137 {
            if self.check {
                return Err(INTERRUPT);
            }
            let dir = std::env::current_exe()
                .map_err(|_| team::IO)?
                .with_file_name("distribution");
            let site = b.site.home().trim_end_matches('/').to_owned();
            let active = session.role;
            let visible = session
                .run
                .entries()
                .iter()
                .filter(|e| !e.limited && e.hidden == 0)
                .map(|e| (e.id, e.title.clone()))
                .collect();
            let stop = Arc::new(AtomicBool::new(false));
            let cancelled = stop.clone();
            let task = std::thread::Builder::new()
                .spawn(move || {
                    crate::library::package::Offer::read(&dir, &site, active, &visible, || {
                        if cancelled.load(Ordering::Acquire) {
                            Err(INTERRUPT)
                        } else {
                            Ok(())
                        }
                    })
                })
                .map_err(|_| team::IO)?;
            session.relay.pack = Some(PackJob {
                stop,
                task: Some(task),
            });
            self.win.set(PRIMARY, "Arrêter");
            self.win.status("Vérification du cache d’historique…");
            return Ok(());
        }
        if op == 138 {
            let filter = raw.to_lowercase();
            let list = session
                .relay
                .cached
                .iter()
                .filter(|(_, t)| t.to_lowercase().contains(&filter))
                .map(|(id, t)| format!("#{id} • {t}"))
                .take(100)
                .collect::<Vec<_>>();
            if list.is_empty() {
                return Err("Aucun titre correspondant dans le cache accepté pour cette session.");
            }
            self.win.set(OUTPUT, &list.join("\r\n"));
            return Ok(());
        }
        if op == 136 {
            if self.check {
                return Err(INTERRUPT);
            }
            let ctx = (seq, policy::generation());
            if !self.win.confirm("Oublier les citations et la demande de reprise de cette session Relais ? Le relevé, les tickets GLPI et les archives restent inchangés."){return Err("Effacement annulé.")}
            session.verify_relay(b)?;
            let n = session.relay.forget(
                ctx,
                |_| true,
                || {
                    if policy::generation() == ctx.1 && session.sequence == ctx.0 {
                        Ok(())
                    } else {
                        Err(INTERRUPT)
                    }
                },
            )?;
            self.win.set(ENTRY, "");
            self.win.set(
                OUTPUT,
                &format!(
                    "Observations oubliées pour {n} ticket(s). Le relevé source est conservé."
                ),
            );
            self.win.status("Citations de la session effacées.");
            return Ok(());
        }
        let entries = session.run.entries();
        if op == 132 {
            session.relay.turn = None;
            let turn = Turn::search(entries, seq, raw)?;
            self.win.set(OUTPUT, &turn.report(entries, seq)?);
            session.relay.turn = Some(turn);
            self.win.status("Sources du relevé. Aucune écriture.");
            return Ok(());
        }
        let turn = session.relay.turn.as_ref().ok_or(EXPIRED)?;
        if op == 135 {
            if !turn.interrupted || raw != turn.request {
                return Err(EXPIRED);
            }
            if !self.win.confirm(
                "Relire les sources du relevé de cette demande sans relancer la rédaction ?",
            ) {
                return Err("Reprise annulée.");
            }
            session.verify_relay(b)?;
            let text = session
                .relay
                .turn
                .as_mut()
                .ok_or(EXPIRED)?
                .recover(entries, seq, raw)?;
            self.win.set(OUTPUT, &text);
            self.win.status("Extraits revérifiés dans ce relevé.");
            return Ok(());
        }
        let (ticket, q) = raw.split_once(';').unwrap_or((raw, ""));
        let id = ticket
            .trim()
            .trim_start_matches('#')
            .parse()
            .map_err(|_| MISSING)?;
        let e = turn.current(entries, seq, id)?;
        if op == 134 {
            if session.dirty() || !q.is_empty() {
                return Err("Enregistrez le brouillon et indiquez seulement le numéro cité.");
            }
            if !self
                .win
                .confirm(&format!("Ouvrir le ticket #{id} et quitter le relevé ?"))
            {
                return Err("Ouverture annulée.");
            }
            session.verify_relay(b)?;
            b.go(&b.site.ticket(id)).map_err(|_| INTERRUPT)?;
            self.collection = None;
            self.win.set(OUTPUT, "");
            self.win.status("Ouverture de la citation…");
            return Ok(());
        }
        if op != 133 || q.trim().is_empty() || q.len() > 1200 || q.contains(['\n', '\r', '\0']) {
            return Err(hint(133));
        }
        let solution = e
            .single_solution()
            .filter(|_| matches!(signals::status(&e.status), 5 | 6))
            .ok_or(EMPTY)?
            .to_string();
        let title = e.title.clone();
        if self.check||self.assistant.busy()||!self.win.confirm(&format!("Utiliser le modèle local avec la solution publique du ticket #{id} et votre question ? Aucune modification du ticket.")){return Err("Rédaction annulée.")}
        session.verify_relay(b)?;
        self.power.request(false)?;
        let q = q.trim().to_owned();
        let epoch = policy::generation();
        let stop = Arc::<AtomicBool>::default();
        let flag = stop.clone();
        let handle = std::thread::Builder::new()
            .spawn(move || {
                crate::assistant::answer_ticket(&q, &title, &solution, || {
                    flag.load(Ordering::Acquire)
                        || policy::generation() != epoch
                        || policy::blocked()
                })
            })
            .map_err(|_| INTERRUPT)?;
        session.relay.job = Some(Job {
            stop,
            handle: Some(handle),
            id,
        });
        self.win.set(PRIMARY, "Interrompre");
        self.win.status("Rédaction locale en cours…");
        Ok(())
    }
    pub(in crate::ui) fn live_tick(&mut self) {
        let Some(s) = self.collection.as_mut() else {
            return;
        };
        if let Some(job) = s.relay.pack.as_ref() {
            let valid = || {
                self.win.selected(PANEL) == COLLECT
                    && self.win.selected(OPTION) == 137
                    && !policy::blocked()
                    && s.relay.connected == Some((s.sequence, policy::generation()))
                    && s.role == policy::profile().active()
                    && self.browser.as_ref().and_then(Browser::current) == s.revision
            };
            if !valid() {
                s.relay = Relay::default();
                return;
            }
            if !job.task.as_ref().is_some_and(|h| h.is_finished()) {
                return;
            }
            let mut j = s.relay.pack.take().unwrap();
            self.win.set(PRIMARY, "Vérifier…");
            let result = (|| -> Result<_> {
                let offer = j
                    .task
                    .take()
                    .ok_or(INTERRUPT)?
                    .join()
                    .map_err(|_| INTERRUPT)??;
                let b = self.browser.as_ref().ok_or(INTERRUPT)?;
                s.verify_relay(b)?;
                if j.stop.load(Ordering::Acquire) {
                    return Err(INTERRUPT);
                }
                let accept=self.win.confirm(&format!("Utiliser les {} titres du cache privé déjà visibles à l’identique dans le relevé vérifié ? Ce choix ne vaut que pour la session en cours. Aucun corps de ticket ne sera copié.",offer.count()));
                offer.decide(accept, || {
                    if s.relay.connected != Some((s.sequence, policy::generation()))
                        || self.win.selected(PANEL) != COLLECT
                        || self.win.selected(OPTION) != 137
                    {
                        return Err(INTERRUPT);
                    }
                    s.verify_relay(b)
                })
            })();
            match result {
                Ok(rows) => {
                    self.win.set(OUTPUT,&format!("{} titres du cache en mémoire. Utilisez « Rechercher dans les titres du cache ». Le relevé reste intact.",rows.len()));
                    s.relay.cached = rows
                }
                Err(e) => self.win.set(OUTPUT, e),
            }
            self.win.status("Contrôle du cache terminé.");
            return;
        }
        let Some(j) = &s.relay.job else { return };
        let visible = self.win.selected(PANEL) == COLLECT && self.win.selected(OPTION) == 133;
        let current = self.browser.as_ref().and_then(Browser::current);
        if !visible
            || current != s.revision
            || s.role != policy::profile().active()
            || policy::blocked()
            || s.relay.connected != Some((s.sequence, policy::generation()))
        {
            s.relay = Relay::default();
            return;
        }
        if !j.handle.as_ref().is_some_and(|h| h.is_finished()) {
            return;
        }
        self.win.set(PRIMARY, "Rédiger…");
        let Some(mut job) = s.relay.job.take() else {
            return;
        };
        let Some(b) = self.browser.as_ref() else {
            return;
        };
        if s.verify_relay(b).is_err() {
            s.relay = Relay::default();
            self.win.set(OUTPUT, INTERRUPT);
            return;
        }
        let Some(turn) = s.relay.turn.as_mut() else {
            return;
        };
        if turn.current(s.run.entries(), s.sequence, job.id).is_err() {
            self.win.set(OUTPUT, EXPIRED);
            return;
        }
        let result = job
            .handle
            .take()
            .and_then(|h| h.join().ok())
            .unwrap_or(Err(INTERRUPT));
        if job.stop.load(Ordering::Acquire) || result.is_err() {
            turn.interrupted = true;
            self.win.set(
                OUTPUT,
                &format!(
                    "{}\r\nPour reprendre les sources de la demande • {}",
                    result.err().unwrap_or("Rédaction interrompue."),
                    turn.request
                ),
            );
            self.win.status("Rédaction interrompue.");
        } else if let Ok(text) = result {
            self.win.set(
                OUTPUT,
                &format!("{text}\r\n\r\nSource • ticket #{}", job.id),
            );
            self.win.status("Proposition locale. Aucun envoi.");
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn row(id: u64, visibility: &str) -> Entry {
        let mut e = Entry::new(id, "Imprimante", "2026-03-04", "Résolu").unwrap();
        e.read_sections(
            &[Section {
                name: "Échanges".into(),
                kind: "timeline".into(),
                headers: [
                    "Type",
                    "Date",
                    "Auteur",
                    "Contenu",
                    "Informations",
                    "Visibilité",
                ]
                .map(String::from)
                .to_vec(),
                rows: vec![
                    [
                        "Solution",
                        "2026-03-20",
                        "A",
                        "Papier coincé",
                        "",
                        "Publique",
                    ]
                    .map(String::from)
                    .to_vec(),
                    [
                        "Suivi",
                        "2026-03-11",
                        "B",
                        "Nouvelle bobine",
                        "",
                        visibility,
                    ]
                    .map(String::from)
                    .to_vec(),
                ],
            }],
            false,
        );
        e
    }
    #[test]
    fn scoped_forget_with_repeated_citations_and_change_during_confirmation() {
        let context = (12, 7);
        let make = |entries: &[Entry]| Relay {
            connected: Some(context),
            turn: Some(Turn::search(entries, 12, "bobine").unwrap()),
            ..Relay::default()
        };
        let rows = [row(1, "Publique"), row(2, "Publique"), row(1, "Publique")];
        let mut a = make(&rows);
        let mut b = make(&rows[..1]);
        assert!(a.forget((13, 7), |_| panic!(), || Ok(())).is_err());
        assert!(a.forget(context, |_| false, || panic!()).is_err());
        assert!(a.forget(context, |_| true, || Err(INTERRUPT)).is_err());
        let erase = |r: &mut Relay| r.forget(context, |_| true, || Ok(())).unwrap();
        let counts = [erase(&mut a), erase(&mut a), erase(&mut b)];
        assert_eq!(
            counts,
            serde_json::from_str::<[usize; 3]>(include_str!("../../../../parity/observed.json"))
                .unwrap()
        );
        assert!(a.turn.is_none() && b.turn.is_none());
        assert!(Turn::search(&rows, 12, "bobine").is_ok());
    }
    #[test]
    fn source_dates_privacy_interruption_and_staleness() {
        let mut entries = vec![row(42, "Publique"), row(71, "Privée"), row(85, "")];
        let mut t = Turn::search(&entries, 12, "bobine;2026-03-11;2026-03-11").unwrap();
        assert_eq!(t.sources.len(), 1);
        assert!(t.report(&entries, 12).unwrap().contains("Nouvelle bobine"));
        assert!(t.current(&entries, 12, 71).is_err());
        assert!(Turn::search(&entries, 12, "bobine;2026-03-12").is_err());
        assert!(t.report(&entries, 13).is_err());
        let request = t.request.clone();
        assert!(t.recover(&entries, 12, &request).is_err());
        t.interrupted = true;
        assert!(t.recover(&entries, 12, "wrong").is_err());
        assert!(t.recover(&entries, 12, &request).unwrap().contains("#42"));
        assert!(t.recover(&entries, 12, &request).is_err());
        entries[0].title = "Modifié".into();
        assert!(t.report(&entries, 12).is_err());
        entries[0] = row(42, "Publique");
        entries.push(row(42, "Publique"));
        assert!(t.current(&entries, 12, 42).is_err());
        entries.pop();
        t.created -= MAX_AGE;
        assert!(t.current(&entries, 12, 42).is_err());
    }
}
