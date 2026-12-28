//! Native workspace for imported local sources. The simulation cannot open an external document.
use super::*;
use crate::{
    guides::{Change, Hub, Queue, STALE, Selection, scan::Scan},
    team::{self, Result as Local},
};
use std::{
    path::PathBuf,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
    thread::JoinHandle,
};
pub(super) const CHOICES: &[&str] = &[
    "État et capacité",
    "Choisir un texte ou un DOCX",
    "Comparer les fichiers à importer",
    "Confirmer l’import",
    "Lire un guide ou un passage",
    "Rechercher dans les guides actifs",
    "Renseigner la provenance",
    "Activer un guide",
    "Désactiver un guide",
    "Comparer deux éditions",
    "Remplacer par la nouvelle édition",
    "Retirer un guide du poste",
    "Préparer l’index lexical",
    "Traiter en priorité",
    "Arrêter et abandonner les aperçus",
    "Choisir un PDF pour l’OCR",
    "Relire une page scannée",
    "Importer l’OCR • masquer les nombres",
    "Importer l’OCR • nombres vérifiés",
    "Interroger Relais sur un extrait",
];
fn hint(i: usize) -> &'static str {
    match i {
        0 => {
            "Confidentiel • guides du poste pour cette installation. Copiez un identifiant dans le champ pour consulter une édition."
        }
        1 => {
            "Choisissez un fichier TXT, Markdown ou Word DOCX. Sélectionnez ensuite « Comparer les fichiers à importer »."
        }
        2 => {
            "Un chemin absolu par ligne. Les fichiers admissibles ne seront importés qu’après relecture du comparatif."
        }
        3 => "Recopiez le code de sélection, valable cinq minutes.",
        4 => {
            "Identifiant du guide, identifiant:00001 pour un passage ou identifiant:+40 pour la suite."
        }
        5 => "Quelques mots. Les extraits sont tirés des guides actifs uniquement.",
        6 => {
            "Identifiant;origine;propriétaire;édition;AAAA-MM-JJ. Origine vide, Procédure officielle, Pratique locale ou Brouillon."
        }
        7 | 8 | 11 => "Identifiant du guide. L’original sur disque reste intact.",
        9 => {
            "Ancien identifiant;nouvel identifiant. Le changement de version demande une confirmation distincte."
        }
        10 => "Recopiez le code de comparaison des deux éditions.",
        12 => {
            "Identifiant, ou champ vide pour tous les guides actifs. La recherche directe reste disponible avant indexation."
        }
        13 => {
            "Identifiant d’un guide en attente. L’ordre de préparation ne change pas la pertinence des résultats."
        }
        14 => {
            "Arrête le traitement et oublie les aperçus. Les guides déjà préparés restent disponibles."
        }
        15 => {
            "Sélectionnez un PDF local, puis indiquez le numéro de la page scannée à reconnaître."
        }
        16 => {
            "Numéro de page. Contrôlez et corrigez le texte avant de choisir l’import avec ou sans nombres."
        }
        17 | 18 => {
            "Relisez le texte reconnu et corrigez-le. Ne conservez les nombres qu’après vérification sur l’original."
        }
        19 => {
            "Question de 600 caractères au maximum. Relisez le meilleur extrait avant envoi au moteur local."
        }
        _ => "Action inconnue.",
    }
}
enum Output {
    Pdf(Scan, String),
    Answer(String),
}
struct Task {
    stop: Arc<AtomicBool>,
    handle: Option<JoinHandle<Local<Output>>>,
    revision: u64,
}
impl Drop for Task {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release)
    }
}
#[derive(Default)]
pub(super) struct Guides {
    scope: Option<(String, Role)>,
    pending: Option<Selection>,
    scan: Option<Scan>,
    comparison: Option<(String, String, String, u64)>,
    queue: Option<Queue>,
    due: Option<Instant>,
    task: Option<Task>,
}
impl Guides {
    pub(super) fn active(&self) -> bool {
        self.scope.is_some()
    }
    fn clear(&mut self) {
        *self = Self::default()
    }
    fn launch(
        &mut self,
        revision: u64,
        job: impl FnOnce(Arc<AtomicBool>) -> Local<Output> + Send + 'static,
    ) -> Local<()> {
        let stop = Arc::new(AtomicBool::new(false));
        let flag = stop.clone();
        let handle = std::thread::Builder::new()
            .spawn(move || job(flag))
            .map_err(|_| team::IO)?;
        self.task = Some(Task {
            stop,
            handle: Some(handle),
            revision,
        });
        Ok(())
    }
}
fn role() -> Role {
    policy::profile().active()
}
fn show(win: &Window, s: &str) {
    win.set(OUTPUT, &s.replace("\r\n", "\n").replace('\n', "\r\n"))
}
impl Window {
    fn document_file(&self, pdf: bool) -> Local<PathBuf> {
        let mut name = vec![0u16; 32768];
        let mut pick = OPENFILENAMEW {
            lStructSize: size_of::<OPENFILENAMEW>() as u32,
            hwndOwner: self.hwnd,
            lpstrFile: name.as_mut_ptr(),
            nMaxFile: name.len() as u32,
            lpstrTitle: w!("Choisir un document du poste"),
            lpstrFilter: if pdf {
                w!("PDF\0*.pdf\0\0")
            } else {
                w!("Textes, Markdown et Word\0*.txt;*.md;*.markdown;*.docx\0\0")
            },
            Flags: OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | OFN_NODEREFERENCELINKS | OFN_FILEMUSTEXIST,
            ..Default::default()
        };
        if unsafe { GetOpenFileNameW(&mut pick) } == 0 {
            return Err("Choix annulé.");
        }
        let n = name.iter().position(|c| *c == 0).ok_or(team::IO)?;
        Ok(PathBuf::from(
            String::from_utf16(&name[..n]).map_err(|_| team::IO)?,
        ))
    }
}
impl App {
    pub(super) fn verify_guide_answer(&mut self) -> Local<()> {
        if !self.check
            || !self.check_ai
            || self
                .site()
                .as_ref()
                .is_none_or(|s| s.home() != fixture::HOME)
            || self.win.selected(PANEL) != GUIDES
        {
            return Err(STALE);
        }
        let active = role();
        crate::workspace::require(active, false)?;
        let base = work::local(true)?;
        let mut hub = Hub::open(&base, fixture::HOME, active)?;
        let path = base.join(format!("guide-{}.txt", team::guid()?));
        team::write(&path, b"Le clavier de test est configure en AZERTY.", false)?;
        let selection = Selection::preview(&hub, path.to_str().ok_or(STALE)?)?;
        let code = selection.code.clone();
        let result = selection.commit(&mut hub, &code, role);
        std::fs::remove_file(path).map_err(|_| team::IO)?;
        result?;
        let q = "Quel est le clavier de test ?";
        let hit = hub.search(q, role)?.into_iter().next().ok_or(STALE)?;
        self.guides.scope = Some((fixture::HOME.into(), active));
        self.guides.launch(hub.revision(), move |stop| {
            crate::assistant::answer_guide(q, &hit, || stop.load(Ordering::Acquire))
                .map(Output::Answer)
        })
    }
    pub(super) fn guide_pending(&self) -> bool {
        self.guides.task.is_some()
    }
    pub(super) fn guides_command(&mut self, cmd: usize) -> Local<()> {
        let win = &self.win;
        let op = win.selected(OPTION);
        let active = role();
        crate::workspace::require(active, false)?;
        if self.check {
            return Err("Guides du poste désactivés pendant la simulation.");
        }
        let home = self
            .site()
            .ok_or("Indiquez le site GLPI de ce fonds local.")?
            .home()
            .to_owned();
        let scope = (home.clone(), active);
        if self.guides.scope.as_ref() != Some(&scope) {
            self.guides.clear();
            self.guides.scope = Some(scope);
            win.set(ENTRY, "");
            if cmd == PRIMARY {
                return Err("Session modifiée. Reprenez l’opération.");
            }
        }
        let state = &mut self.guides;
        if cmd == SECOND || op == 14 && cmd == PRIMARY {
            state.clear();
            win.set(ENTRY, "");
            show(
                win,
                "Aperçus et traitements abandonnés. Les guides enregistrés restent disponibles.",
            );
            win.status("Arrêt demandé.");
            return Ok(());
        }
        if state.task.is_some() {
            return Err("Traitement en cours. Utilisez Arrêter pour abandonner.");
        }
        let mut hub = Hub::open(&work::local(self.check)?, &home, active)?;
        if cmd != PRIMARY {
            let report = if op == 0 { hub.status() } else { String::new() };
            let extra = state.queue.as_ref().map(Queue::state).unwrap_or_default();
            if !matches!(op, 2 | 17 | 18) {
                win.set(ENTRY, "")
            }
            show(win, &format!("{}\r\n{extra}\r\n{report}", hint(op)));
            win.status("Guides locaux • consultation technique.");
            return Ok(());
        }
        if state.queue.is_some() && !matches!(op, 0 | 4 | 5 | 13 | 14) {
            return Err("Terminez ou arrêtez la préparation avant cette opération.");
        }
        let input = win.get(ENTRY);
        let text = input.trim();
        let browser = &self.browser;
        let check = || {
            let current = browser
                .as_ref()
                .map(|b| b.site.clone())
                .or_else(|| Site::parse(&win.get(HOST)));
            if policy::blocked()
                || role() != active
                || current.as_ref().is_none_or(|s| s.home() != home)
                || win.selected(PANEL) != GUIDES
                || win.selected(OPTION) != op
                || win.get(ENTRY) != input
            {
                return Err(STALE);
            }
            Ok(())
        };
        let approve = |message: &str| -> Local<()> {
            if !win.confirm(&format!("{home}\n{message}")) {
                return Err("Opération annulée.");
            }
            check()
        };
        let output = match op {
            0 => hub.status(),
            1 => {
                let path = win.document_file(false)?;
                check()?;
                win.set(ENTRY, path.to_str().ok_or(team::IO)?);
                show(win, hint(1));
                return Ok(());
            }
            2 => {
                state.pending = None;
                let batch = Selection::preview(&hub, text)?;
                let report = batch.report.clone();
                if batch.count() > 0 {
                    state.pending = Some(batch)
                }
                report
            }
            3 => {
                let batch = state.pending.take().ok_or(STALE)?;
                if batch.code != text {
                    return Err(STALE);
                }
                approve(&format!(
                    "Importer les {} guides de la sélection {text} sur ce poste ?",
                    batch.count()
                ))?;
                let n = batch.commit(&mut hub, text, role)?;
                format!("{n} guide(s) importé(s).\r\n{}", hub.status())
            }
            4 => hub.read(text)?,
            5 => {
                let hits = hub.search(text, role)?;
                if hits.is_empty() {
                    "Aucun passage correspondant.".into()
                } else {
                    hits.iter()
                        .map(|h| h.display())
                        .collect::<Vec<_>>()
                        .join("\r\n\r\n")
                }
            }
            6 => {
                let parts: Vec<_> = text.split(';').map(str::trim).collect();
                let [id, a, o, e, d] = parts[..] else {
                    return Err(hint(op));
                };
                approve(&format!(
                    "Modifier la provenance de {} ?\n{text}",
                    hub.guide(id)?.name
                ))?;
                hub.change(Change::Describe(id, [a, o, e, d]), role)?;
                hub.guide(id)?.label()
            }
            7 | 8 | 11 => {
                let g = hub.guide(text)?;
                approve(&format!(
                    "{} ?\n{}\nL’original sur disque ne sera pas modifié.",
                    CHOICES[op],
                    g.label()
                ))?;
                let action = if op == 11 {
                    Change::Remove(text)
                } else {
                    Change::Enable(text, op == 7)
                };
                hub.change(action, role)?;
                hub.status()
            }
            9 => {
                state.comparison = None;
                let (old, new) = text.split_once(';').ok_or(hint(9))?;
                let (a, b) = (old.trim(), new.trim());
                let report = hub.compare(a, b)?;
                let code = team::guid()?[..12].to_string();
                state.comparison = Some((a.into(), b.into(), code.clone(), hub.revision()));
                format!("Code de comparaison • {code}\r\n{report}")
            }
            10 => {
                let (a, b, code, rev) = state.comparison.take().ok_or(STALE)?;
                if code != text || rev != hub.revision() {
                    return Err(STALE);
                }
                approve(&format!(
                    "Désactiver {} et activer {} ?\nCode {code}",
                    hub.guide(&a)?.name,
                    hub.guide(&b)?.name
                ))?;
                hub.change(Change::Replace(&a, &b), role)?;
                hub.status()
            }
            12 => {
                let queue = Queue::start(&hub, text)?;
                let report = queue.state();
                state.queue = Some(queue);
                state.due = Some(Instant::now() + Duration::from_secs(2));
                report
            }
            13 => {
                let queue = state.queue.as_mut().ok_or("Aucune préparation en cours.")?;
                queue.prioritize(&hub, text)?;
                queue.state()
            }
            15 => {
                state.scan = None;
                let path = win.document_file(true)?;
                check()?;
                let bind = hub.bound();
                state.launch(hub.revision(), move |_| {
                    Scan::select(bind, path).map(|(s, m)| Output::Pdf(s, m))
                })?;
                "Ouverture du PDF local…".into()
            }
            16 => {
                let page = text.parse().map_err(|_| hint(16))?;
                let scan = state.scan.as_ref().ok_or(STALE)?.clone();
                scan.check(&hub)?;
                state.scan = None;
                state.launch(hub.revision(), move |_| {
                    scan.preview(page).map(|(s, m)| Output::Pdf(s, m))
                })?;
                "Reconnaissance locale en cours…".into()
            }
            17 | 18 => {
                let scan = state.scan.take().ok_or(STALE)?;
                scan.check(&hub)?;
                if scan.page() == 0 {
                    return Err(hint(16));
                }
                approve(&format!(
                    "Importer la transcription relue de la page {} ?\n{}",
                    scan.page(),
                    if op == 18 {
                        "Je confirme avoir vérifié chaque nombre sur l’original."
                    } else {
                        "Les nombres incertains seront masqués."
                    }
                ))?;
                let (again, info) = scan.import(&mut hub, text, op == 18, role)?;
                state.scan = Some(again);
                info
            }
            19 => {
                if self.assistant.busy() || text.encode_utf16().count() > 600 {
                    return Err(
                        "Attendez la fin de la génération et limitez la question à 600 caractères.",
                    );
                }
                let hit = hub
                    .search(text, role)?
                    .into_iter()
                    .next()
                    .ok_or("Aucun extrait actif. Reformulez la question.")?;
                approve(&format!(
                    "Confier cette question et cet extrait au moteur local ?\n{text}\n\n{}",
                    hit.display()
                ))?;
                self.power.request(self.check)?;
                let q = text.to_owned();
                state.launch(hub.revision(), move |stop| {
                    crate::assistant::answer_guide(&q, &hit, || stop.load(Ordering::Acquire))
                        .map(Output::Answer)
                })?;
                "Génération locale en cours…".into()
            }
            _ => return Err(team::INVALID),
        };
        check()?;
        win.set(ENTRY, "");
        show(win, &output);
        win.status("Guides du poste • aucune écriture GLPI.");
        Ok(())
    }
    pub(super) fn guides_tick(&mut self) -> Local<()> {
        let win = &self.win;
        let state = &mut self.guides;
        if state.scope.is_none() {
            return Ok(());
        }
        let active = role();
        let home = self
            .browser
            .as_ref()
            .map(|b| b.site.clone())
            .or_else(|| Site::parse(&win.get(HOST)))
            .map(|s| s.home().to_owned())
            .unwrap_or_default();
        if policy::blocked()
            || state.scope.as_ref() != Some(&(home.clone(), active))
            || win.selected(PANEL) != GUIDES
        {
            state.clear();
            if win.selected(PANEL) == GUIDES {
                win.set(OUTPUT, "");
                win.set(ENTRY, "");
            }
            return Ok(());
        }
        if state
            .task
            .as_ref()
            .is_some_and(|t| t.handle.as_ref().is_some_and(JoinHandle::is_finished))
        {
            let mut t = state.task.take().ok_or(STALE)?;
            let handle = t.handle.take().ok_or(STALE)?;
            let result = handle.join().map_err(|_| team::IO)??;
            let hub = Hub::open(&work::local(self.check)?, &home, active)?;
            if t.revision != hub.revision() || role() != active {
                return Err(STALE);
            }
            match result {
                Output::Pdf(scan, info) => {
                    scan.check(&hub)?;
                    if scan.page() == 0 {
                        show(win, &info)
                    } else {
                        win.set(ENTRY, &info);
                        show(win, hint(17));
                    }
                    state.scan = Some(scan)
                }
                Output::Answer(answer) => show(win, &answer),
            }
            win.status("Résultat local disponible. Vérifiez la source.");
        }
        if state.due.is_some_and(|d| d <= Instant::now())
            && let Some(queue) = &mut state.queue
        {
            let mut hub = Hub::open(&work::local(self.check)?, &home, active)?;
            let done = queue.step(&mut hub, role)?;
            win.status(&queue.state());
            if done {
                state.queue = None;
                state.due = None;
                win.status("Index lexical prêt.");
                if matches!(win.selected(OPTION), 0 | 12 | 13) {
                    show(win, &hub.status());
                }
            } else {
                state.due = Some(Instant::now() + Duration::from_millis(650));
            }
        }
        Ok(())
    }
}
