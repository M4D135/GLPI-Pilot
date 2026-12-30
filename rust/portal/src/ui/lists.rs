//! Separate, transient local views. No imported row can become a verified GLPI entry.
use super::*;
mod differences;
mod layout;

pub(super) fn structural_key(headers: &[String]) -> String {
    layout::fingerprint(headers)
}
pub(super) fn display_columns(
    input: &serde_json::Value,
    count: usize,
) -> Local<Vec<serde_json::Value>> {
    layout::from_screen(input, count)
}
mod quality;
pub(super) use quality::exercise_quality;
mod retained;
pub(crate) fn clear_retained(base: &Path, role: Role) -> Local<()> {
    let epoch = policy::generation();
    retained::Cache::open(base, role)?.clear(|| {
        !policy::blocked() && policy::profile().active() == role && epoch == policy::generation()
    })
}
pub(crate) type RestoredList = (String, Vec<String>, Vec<Vec<String>>, bool);
pub(crate) fn restore_retained(base: &Path, role: Role) -> Local<RestoredList> {
    retained::restore_raw(base, role)
}
mod synthesis;
pub(super) fn column_family(name: &str) -> &'static str {
    layout::family(name)
}
pub(super) fn cell_display(raw: &str, role: &str) -> String {
    quality::interpret(raw, role)
}
use crate::{
    codec,
    team::{self, Result as Local},
};
use glpi_pilot::copies::{
    LIMIT,
    lists::{
        List,
        mapping::{self, Overrides},
    },
};
use sha2::{Digest, Sha256};
use std::{
    fmt::Write as _,
    path::{Path, PathBuf},
};
use zeroize::Zeroizing;
const NO_DEMO: &str = "Ouvrez d’abord la démonstration de 60 tickets fictifs.";
const EXPIRED: &str = "Aperçu absent, expiré ou modifié. Recommencez la préparation.";
const MISSING: &str = "Ouvrez d’abord une liste ou une simulation dans ce volet.";
const BAD: &str =
    "Choisissez un CSV, TSV, TXT ou XLSX valide de 16 Mio au plus sur un disque local.";
const PAGE: usize = 25;
pub(super) const CHOICES: &[&str] = &[
    "Liste • préparer un fichier…",
    "Simulation • préparer un fichier…",
    "Ouvrir après aperçu…",
    "Annuler la sélection",
    "Fermer la liste",
    "Quitter la simulation",
    "Rechercher",
    "Page de résultats",
    "Lire une cellule",
    "Ajouter au panier",
    "Voir le panier",
    "Vider le panier",
    "Correspondances • état",
    "Correspondances • aperçu",
    "Appliquer à cette liste…",
    "Exporter la sélection CSV ou Excel…",
    "Qualité des colonnes",
    "Démonstration • 60 tickets fictifs",
    "Démonstration • fiche et conversation",
    "Démonstration • rechercher un symptôme",
    "Démonstration • rechercher dans les suivis",
    "Démonstration • statistiques par statut",
    "Hors connexion • état",
    "Hors connexion • conserver la liste…",
    "Hors connexion • restaurer…",
    "Hors connexion • effacer les copies…",
    "Synthèse • réglages",
    "Synthèse • enregistrer les réglages…",
    "Synthèse • préparer sur la sélection",
    "Synthèse • calculer avec citations",
    "Synthèse • annuler la préparation",
    "Écarts • comparer la liste entière à un CSV…",
    "Écarts • voir le bilan ou une cellule",
    "Écarts • exporter le diagnostic JSON…",
    "Colonnes • ordre et visibilité",
    "Colonnes • enregistrer la disposition…",
    "Colonnes • rétablir les valeurs par défaut…",
];
fn help(n: usize) -> &'static str {
    match n {
        31 => {
            "Choisissez un CSV du poste avec les mêmes numéros de tickets. Toutes les lignes de la liste seront comparées sur les colonnes communes."
        }
        32 => {
            "Laissez vide pour le bilan ou saisissez le numéro affiché d’un écart pour consulter ses valeurs privées."
        }
        33 => {
            "Créer un diagnostic local en clair. Les valeurs privées des cellules seront incluses."
        }
        26 => "Afficher le profil local de synthèse. Aucune clé et aucun envoi.",
        27 => {
            "Modifier les réglages affichés. Conserver la révision. Maximum de 1 à 200 tickets et délai de 10 à 180 s. Seul le calcul local est actif."
        }
        28 => {
            "Exemple • synthèse par catégorie. Pour limiter les identifiants, ajouter un point-virgule et des numéros séparés par des virgules."
        }
        29 => {
            "Afficher la répartition des seules valeurs préparées. Gardez la demande d’origine. La préparation est valable cinq minutes."
        }
        30 => "Détruire la préparation en mémoire sans modifier la liste.",
        22 => {
            "Vérifier la dernière liste importée conservée par ce profil Windows. Les simulations sont exclues."
        }
        23 => {
            "Conserver en local toutes les lignes du fichier et les correspondances, sans panier ni filtre. Les données sont chiffrées pour ce compte Windows."
        }
        24 => {
            "Recharger la dernière copie vérifiable, sans accès au fichier d’origine ni à GLPI. Le panier en cours sera vidé."
        }
        25 => {
            "Retirer les deux générations du cache de ce profil. La liste déjà ouverte et son fichier d’origine restent intacts."
        }
        0 | 1 => {
            "Laissez vide pour choisir un CSV, TSV, TXT ou XLSX, ou indiquez son chemin absolu. La simulation possède son propre panier. Quitter ce volet efface les listes du volet."
        }
        2 => {
            "Ouvrir après vérification du fichier. La sélection est valable vingt minutes. Les fiches du portail restent séparées."
        }
        3 => "Abandonner la sélection sans modifier les lignes ouvertes.",
        4 => "Fermer la liste importée et vider son panier.",
        5 => "Effacer la simulation et retrouver la liste et le panier précédents.",
        6 => "Texte présent dans une colonne. Laissez vide pour afficher toutes les lignes.",
        7 => "Numéro de page des résultats ou du panier, à partir de 1.",
        8 => {
            "Ligne et colonne à partir de 1, par exemple 2;3. Les numéros de ligne restent ceux de la liste complète."
        }
        9 => {
            "Numéros de ligne séparés par des virgules. Le panier peut contenir 10 000 lignes distinctes."
        }
        10 => "Voir les lignes sélectionnées dans cette liste uniquement.",
        11 => "Vider le panier de cette liste uniquement.",
        12 => {
            "Les ambiguïtés doivent être levées explicitement. Les correspondances sont limitées à cette liste."
        }
        13 => {
            "Objet JSON des colonnes imposées. Exemple • {\"id\":\"Numéro\",\"title\":\"Objet\"}. Utilisez {} pour retrouver le mode automatique."
        }
        14 => {
            "Appliquer le dernier aperçu de correspondances à cette liste uniquement. Les données d’origine restent intactes."
        }
        15 => {
            "Laissez vide pour choisir le fichier ou saisissez un nouveau chemin .csv ou .xlsx. Exporte toute la sélection, y compris les pages non affichées. Les cellules ne sont pas anonymisées."
        }
        16 => {
            "Qualité de la sélection. Saisissez une page à partir de 1 pour les anomalies. Les dates sans fuseau sont lues en UTC."
        }
        34 => {
            "Afficher les familles et charger la disposition dans la saisie. Les indices du JSON commencent à zéro."
        }
        35 => {
            "Modifiez DisplayIndex, Visible, Width et AutoWidth dans le JSON. La vue ne modifie ni le fichier ni ses exports."
        }
        36 => "Rétablir l’ordre d’origine et rendre toutes les colonnes visibles.",
        17 => "Ouvrir les 60 tickets fictifs. Quittez la simulation pour revenir à votre liste.",
        18 => "Numéro fictif de 1 à 60. Fiche complète avec suivis, tâche et solution disponible.",
        19..=21 => {
            "Sur la sélection fictive active. Symptôme ; début ; fin (facultatifs). Dates AAAA-MM-JJ."
        }
        _ => "Présence des valeurs et nombre de valeurs distinctes par colonne dans la sélection.",
    }
}
fn clean(s: &str, n: usize) -> String {
    let mut t = s
        .chars()
        .take(n)
        .map(|c| {
            if c.is_control() || matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}') {
                ' '
            } else {
                c
            }
        })
        .collect::<String>();
    if s.chars().nth(n).is_some() {
        t.push('…')
    }
    t
}
fn number(s: &str) -> Local<usize> {
    s.trim()
        .parse::<usize>()
        .ok()
        .and_then(|n| n.checked_sub(1))
        .ok_or("Numéro invalide. Commencez à 1.")
}
pub(super) fn decode(bytes: &[u8]) -> Local<(List, bool)> {
    if bytes.starts_with(&[255, 254, 0, 0])
        || bytes.starts_with(&[0, 0, 254, 255])
        || [
            &[0x89, 80, 78, 71][..],
            &[255, 216, 255],
            &[208, 207, 17, 224],
            &[31, 139],
            &[127, 69, 76, 70],
        ]
        .iter()
        .any(|b| bytes.starts_with(b))
    {
        return Err(BAD);
    }
    let (body, legacy) = match codec::decode(bytes, false) {
        Some(s) => (s, false),
        None if bytes.starts_with(&[255, 254])
            || bytes.starts_with(&[254, 255])
            || bytes.starts_with(&[239, 187, 191]) =>
        {
            return Err(BAD);
        }
        None => (codec::legacy(bytes), true),
    };
    Ok((List::csv(&body)?, legacy))
}
fn bytes(p: &Path) -> Local<Zeroizing<Vec<u8>>> {
    crate::guides::local_read(p, LIMIT)
        .map(Zeroizing::new)
        .map_err(|_| BAD)
}
struct Pending {
    path: PathBuf,
    digest: [u8; 32],
    since: Instant,
    simulation: bool,
    view: View,
}
impl Pending {
    fn prepare(path: &Path, simulation: bool) -> Local<Self> {
        let ext = path
            .extension()
            .and_then(|s| s.to_str())
            .ok_or(BAD)?
            .to_ascii_lowercase();
        let data = bytes(path)?;
        let (table, note) = match ext.as_str() {
            "xlsx" => (
                List::excel(&data)?,
                "Première feuille visible. Formules, données masquées et résultats calculés exclus.",
            ),
            "csv" | "tsv" | "txt" => {
                let (t, legacy) = decode(&data)?;
                (
                    t,
                    if legacy {
                        "Windows-1252 • vérifiez les accents."
                    } else {
                        "CSV • séparateur vérifié."
                    },
                )
            }
            _ => return Err(BAD),
        };
        let name = clean(path.file_name().and_then(|n| n.to_str()).ok_or(BAD)?, 220);
        let description = format!(
            "{} • {} • {} ligne(s), {} colonne(s)\r\n{note}\r\nCouverture GLPI non vérifiée. Aucune fiche détaillée.",
            if simulation {
                "Simulation"
            } else {
                "Liste privée"
            },
            name,
            table.rows().len(),
            table.headers.len()
        );
        let indices = (0..table.rows().len()).collect();
        let view = View {
            name,
            tasks: None,
            table,
            description,
            indices,
            map: Overrides::new(),
            only: false,
            layout: vec![],
        };
        Ok(Self {
            path: path.to_owned(),
            digest: Sha256::digest(&*data).into(),
            since: Instant::now(),
            simulation,
            view,
        })
    }
    fn current(&self, now: Instant) -> bool {
        now.checked_duration_since(self.since)
            .is_some_and(|t| t < Duration::from_secs(1200))
    }
    fn check(&self) -> Local<()> {
        if !self.current(Instant::now())
            || <[u8; 32]>::from(Sha256::digest(&*bytes(&self.path)?)) != self.digest
        {
            return Err(EXPIRED);
        }
        Ok(())
    }
}
struct View {
    name: String,
    tasks: Option<[String; 6]>,
    table: List,
    description: String,
    indices: Vec<usize>,
    map: Overrides,
    only: bool,
    layout: Vec<layout::Column>,
}

pub(super) fn exercise_section(
    table: &List,
    tasks: &[String; 6],
    index: usize,
) -> Local<glpi_pilot::ticket::treatment::Section> {
    let r = table
        .rows()
        .get(index)
        .ok_or("Choisissez un numéro de 1 à 60.")?;
    if r.len() != 23 {
        return Err(NO_DEMO);
    }
    let mut lines = Vec::new();
    let mut add = |kind: &str, date: &str, who: &str, text: &str| {
        lines.push(
            [kind, date, who, text, "", "Publique"]
                .map(String::from)
                .to_vec(),
        )
    };
    add("Suivi", &r[4], &r[6], &r[18]);
    add(
        "Suivi",
        &r[4],
        &r[9],
        "Diagnostic d'exercice : symptôme reproduit sur le matériel fictif ; vérifications préparées.",
    );
    add(
        "Tâche",
        &r[3],
        &r[9],
        &format!("{} Durée fictive : 30 minutes.", tasks[index % 6]),
    );
    if !r[22].is_empty() {
        add("Solution", &r[20], &r[9], &r[22])
    }
    Ok(glpi_pilot::ticket::treatment::Section {
        name: "Traitement fictif".into(),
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
        rows: lines,
    })
}
impl View {
    fn demo(today: &str) -> Local<Self> {
        let day = today.parse().map_err(|_| BAD)?;
        let exercise = glpi_pilot::copies::lists::demo::create(day)?;
        let indices = (0..exercise.table.rows().len()).collect();
        Ok(Self {
            name: String::new(),
            table: exercise.table,
            description: format!(
                "Démonstration • 60 tickets fictifs • 6 techniciens • {today}\r\nDonnées d’exercice en mémoire, sans accès GLPI."
            ),
            indices,
            map: Overrides::new(),
            only: false,
            layout: vec![],
            tasks: Some(exercise.tasks),
        })
    }
    fn conversation(&self, index: usize) -> Local<glpi_pilot::ticket::treatment::Section> {
        let tasks = self.tasks.as_ref().ok_or(NO_DEMO)?;
        exercise_section(&self.table, tasks, index)
    }
    fn demo_report(&self, op: usize, input: &str) -> Local<String> {
        if self.tasks.is_none() {
            return Err(NO_DEMO);
        }
        let mut out = format!("{}\r\n\r\n", self.description);
        if op == 18 {
            let index = number(input)?;
            let section = self.conversation(index)?;
            let row = &self.table.rows()[index];
            for (field, cell) in self.table.headers.iter().zip(row) {
                if !cell.is_empty() {
                    let _ = write!(out, "{field} • {}\r\n", cell.replace('\n', ", "));
                }
            }
            for line in section.rows {
                let _ = write!(
                    out,
                    "\r\n{} • {} • {}\r\n{}\r\n",
                    line[0], line[1], line[2], line[3]
                );
            }
        } else {
            let mut query = crate::conversations::Query::parse(input, op == 20, op == 21)?;
            for &i in &self.indices {
                let row = &self.table.rows()[i];
                let mut item =
                    crate::conversations::Entry::new((i + 1) as u64, &row[1], &row[4], &row[2])?;
                item.read_sections(&[self.conversation(i)?], false);
                query.visit(&item)
            }
            out.push_str(&query.report());
        }
        Ok(out)
    }
}

impl View {
    fn search(&mut self, query: &str, only: bool) -> Local<()> {
        self.indices = self.table.search(query, only)?;
        self.only = only;
        Ok(())
    }
    fn page(&self, page: usize) -> Local<String> {
        let pages = self.indices.len().div_ceil(PAGE).max(1);
        if page >= pages {
            return Err("Page hors sélection.");
        }
        let mut out = format!(
            "{}\r\n{} sélectionnée(s) • page {} sur {} • panier {}\r\n",
            self.description,
            self.indices.len(),
            page + 1,
            pages,
            self.table.basket().len()
        );
        let columns = layout::normalize(&self.layout, self.table.headers.len());
        let shown = layout::visible(&columns);
        for col in &shown {
            let i = col.index();
            write!(
                out,
                "{} {} | ",
                i + 1,
                clean(&self.table.headers[i], col.limit().min(60))
            )
            .unwrap()
        }
        for &i in self.indices.iter().skip(page * PAGE).take(PAGE) {
            write!(out, "\r\nLigne {} • ", i + 1).unwrap();
            for col in &shown {
                let cell = &self.table.rows()[i][col.index()];
                if out.len() > 150_000 {
                    out.push_str("\r\nAffichage limité. Utilisez Lire une cellule.");
                    return Ok(out);
                }
                write!(out, "{} | ", clean(cell, col.limit())).unwrap()
            }
        }
        Ok(out)
    }
    fn cell(&self, input: &str) -> Local<String> {
        let err = "Ligne ou colonne absente de cette sélection.";
        let (i, k) = input.split_once(';').ok_or(err)?;
        let (i, k) = (number(i)?, number(k)?);
        if self.indices.binary_search(&i).is_err() {
            return Err(err);
        }
        let raw = self.table.rows()[i].get(k).ok_or(err)?;
        let roles = mapping::resolve(&self.table.headers, &self.map);
        let binding = roles.iter().find(|r| r.index == Some(k));
        let role = binding.map_or("Texte", |r| r.label);
        let value = quality::interpret(raw, binding.map_or("text", |r| r.key));
        Ok(format!(
            "Ligne {} • {} • {role}\r\nValeur source • {}\r\nInterprétation • {}",
            i + 1,
            clean(&self.table.headers[k], 500),
            clean(raw, 32767),
            clean(&value, 32767)
        ))
    }
    fn mapping(&self, map: &Overrides) -> String {
        let mut text = format!(
            "{}\r\nCorrespondances • jusqu’à six exemples par rôle",
            self.description
        );
        for b in mapping::resolve(&self.table.headers, map) {
            write!(
                text,
                "\r\n{} ({}) • {} • {}",
                b.label,
                b.key,
                b.state,
                clean(&b.header, 500)
            )
            .unwrap();
            if let Some(i) = b.index {
                for row in self.table.rows().iter().take(6) {
                    write!(text, " | {}", clean(&row[i], 100)).unwrap()
                }
            }
        }
        text
    }
}
#[derive(Default)]
pub(super) struct Lists {
    differences: Option<differences::Report>,
    synthesis: Option<(String, synthesis::Plan)>,
    owner: Option<Role>,
    pending: Option<Pending>,
    file: Option<View>,
    simulation: Option<View>,
    proposal: Option<(String, Overrides, Instant)>,
}
impl Lists {
    pub(super) fn active(&self) -> bool {
        self.owner.is_some()
    }
    fn view(&mut self) -> Local<&mut View> {
        self.simulation
            .as_mut()
            .or(self.file.as_mut())
            .ok_or(MISSING)
    }
    fn open(&mut self, guard: impl FnOnce() -> bool) -> Local<String> {
        self.proposal = None;
        let item = self.pending.take().ok_or(EXPIRED)?;
        item.check()?;
        if !guard() || !item.current(Instant::now()) {
            return Err(EXPIRED);
        }
        if item.simulation {
            self.simulation = Some(item.view)
        } else {
            self.simulation = None;
            self.file = Some(item.view)
        }
        self.view()?.page(0)
    }
    fn close(&mut self, simulation: bool) -> Local<String> {
        if !simulation && self.simulation.is_some() {
            return Err("Quittez la simulation avant de fermer la liste.");
        }
        self.pending = None;
        self.proposal = None;
        if simulation {
            self.simulation = None;
            if let Some(view) = self.file.as_ref() {
                return view.page(0);
            }
            Ok("Simulation fermée.".into())
        } else {
            self.file = None;
            Ok("Liste fermée. Panier effacé.".into())
        }
    }
    fn read(&mut self, op: usize, input: &str) -> Local<String> {
        let view = self.view()?;
        match op {
            6 => view.search(input, false)?,
            7 => return view.page(number(input)?),
            8 => return view.cell(input),
            9 => {
                let rows = input
                    .split(',')
                    .take(10001)
                    .map(number)
                    .collect::<Local<Vec<_>>>()?;
                view.table.add(&rows)?;
                if view.only {
                    view.search("", true)?
                }
            }
            10 => view.search("", true)?,
            11 => {
                view.table.clear();
                if view.only {
                    view.search("", true)?
                }
            }
            16 => {
                let now: chrono::DateTime<chrono::Utc> = std::time::SystemTime::now().into();
                return quality::render(
                    view,
                    now.naive_utc(),
                    if input.is_empty() { 0 } else { number(input)? },
                );
            }
            _ => return Err(BAD),
        }
        view.page(0)
    }
}
impl App {
    pub(super) fn lists_command(&mut self, cmd: usize, op: usize, role: Role) -> Local<()> {
        crate::workspace::require(role, false)?;
        if policy::blocked() || self.sync_job.is_some() || self.collecting() {
            return Err(PROFILE);
        }
        let win = &self.win;
        let lists = &mut self.lists;
        if lists.owner.is_some_and(|last| last != role) {
            *lists = Lists::default();
            win.set(ENTRY, "");
            return Err(EXPIRED);
        }
        lists.owner = Some(role);
        if cmd == SECOND {
            *lists = Lists::default();
            win.set(ENTRY, "");
            win.set(
                OUTPUT,
                "Vues et paniers effacés. Cache hors connexion inchangé.",
            );
            win.status("Volet réinitialisé.");
            return Ok(());
        }
        if cmd != PRIMARY {
            win.status(help(op));
            if cmd == PANEL {
                win.set(OUTPUT, help(op))
            }
            return Ok(());
        }
        let raw = win.get(ENTRY);
        let input = raw.trim();
        let guard = || {
            !policy::blocked()
                && policy::profile().active() == role
                && win.selected(PANEL) == LISTS
                && win.selected(OPTION) == op
                && win.get(ENTRY) == raw
        };
        if !guard() {
            return Err(EXPIRED);
        }
        if !matches!(op, 32 | 33) {
            lists.differences = None
        }
        if op != 29 {
            lists.synthesis = None;
        }
        if op != 14 {
            lists.proposal = None
        }
        if op > 3 {
            lists.pending = None
        }
        let mut form = String::new();
        let result = match op {
            34..=36 => {
                if lists.simulation.is_some() {
                    return Err("Quittez la simulation avant de régler la disposition privée.");
                }
                let view = lists.file.as_mut().ok_or(MISSING)?;
                let base = work::local(self.check)?;
                let headers = &view.table.headers;
                let update = if op == 34 {
                    None
                } else {
                    if !self.check&&!win.confirm("Enregistrer la présentation de ces colonnes pour les fichiers de même structure ? Les données restent inchangées."){return Err("Disposition annulée.")}
                    if !guard() {
                        return Err(EXPIRED);
                    }
                    Some((if op == 36 { "[]" } else { input }, view.layout.as_slice()))
                };
                view.layout = layout::access(&base, role, headers, update, guard)?;
                let mut summary = String::new();
                if op == 34 {
                    form = serde_json::to_string(&view.layout).map_err(|_| BAD)?;
                    for (n, h) in headers.iter().enumerate() {
                        let _ = write!(
                            summary,
                            "\r\n{} • {} • {}",
                            n + 1,
                            layout::family(h),
                            clean(h, 100)
                        );
                    }
                }
                format!(
                    "Disposition • {} visible(s) sur {} • indicateurs et export sur toutes les colonnes.{}\r\n{}",
                    layout::visible(&view.layout).len(),
                    headers.len(),
                    summary,
                    view.page(0)?
                )
            }
            31..=33 => {
                if lists.simulation.is_some() {
                    return Err("Quittez la simulation avant de comparer des données privées.");
                }
                let view = lists.file.as_ref().ok_or(MISSING)?;
                if op == 31 {
                    let choice = files::Selection::LoadList.path(win, input, self.check)?;
                    if !guard() {
                        return Err(EXPIRED);
                    }
                    let path = metrics::file_path(&choice, "csv")?;
                    if self.check && path != work::local(true)?.join("ecarts.csv") {
                        return Err("Fichier extérieur refusé pendant le contrôle.");
                    }
                    let (csv, _) = decode(&bytes(path)?)?;
                    let comparison = differences::Report::compare(&view.table, &view.map, &csv)?;
                    let status = comparison.read("")?;
                    lists.differences = Some(comparison);
                    status
                } else {
                    let report = lists
                        .differences
                        .as_ref()
                        .ok_or("Recommencez la comparaison avec le CSV.")?;
                    if op == 32 {
                        report.read(input)?
                    } else {
                        let choice = files::Selection::Differences.path(win, input, self.check)?;
                        if !guard() {
                            return Err(EXPIRED);
                        }
                        let path = metrics::file_path(&choice, "json")?;
                        if self.check||!win.confirm(&format!("Créer un nouveau fichier contenant les valeurs privées des deux listes en clair ?\n{choice}")){return Err("Export annulé.")}
                        if !guard() {
                            return Err(EXPIRED);
                        }
                        let data = Zeroizing::new(report.export()?);
                        team::write_checked(path, &data, false, || {
                            if guard() { Ok(()) } else { Err(EXPIRED) }
                        })?;
                        format!(
                            "Diagnostic enregistré. Nom de référence • {}",
                            report.name()
                        )
                    }
                }
            }
            26..=30 => {
                if lists.simulation.is_some() {
                    return Err("Quittez la simulation avant d’utiliser la synthèse.");
                }
                let base = work::local(self.check)?;
                let cfg = synthesis::Settings::load(&base, role)?;
                match op {
                    26 => {
                        form = cfg.form()?;
                        format!(
                            "Réglages de synthèse • aucune activation externe. Ni clé ni mot de passe.\r\n{}",
                            form
                        )
                    }
                    27 => {
                        if !self.check&&!win.confirm("Enregistrer ce profil de synthèse sur ce poste ? Seul le moteur local peut calculer. Aucune clé ne sera conservée."){return Err("Opération annulée.")}
                        form = synthesis::Settings::save(&base, role, input, guard)?.form()?;
                        "Réglages enregistrés. La préparation précédente est annulée.".into()
                    }
                    28 => {
                        let plan = synthesis::Plan::build(
                            lists.file.as_ref().ok_or(MISSING)?,
                            &cfg,
                            input,
                        )?;
                        let preview = plan.preview()?;
                        form = input.into();
                        lists.synthesis = Some((form.clone(), plan));
                        preview
                    }
                    29 => {
                        let (asked, plan) = lists.synthesis.take().ok_or(EXPIRED)?;
                        if input != asked {
                            return Err(EXPIRED);
                        }
                        plan.finish(&cfg)?
                    }
                    _ => "Préparation annulée.".into(),
                }
            }
            0 | 1 => {
                lists.pending = None;
                let choice = files::Selection::LoadList.path(win, input, self.check)?;
                if !guard() {
                    return Err(EXPIRED);
                }
                let path = Path::new(&choice);
                if self.check && path != work::local(true)?.join("tickets.csv") {
                    return Err("Fichier extérieur refusé pendant le contrôle.");
                }
                let p = Pending::prepare(path, op == 1)?;
                let text = format!(
                    "Aperçu avant ouverture\r\n{}\r\nOuvrir après aperçu pour remplacer la sélection active.",
                    p.view.page(0)?
                );
                if !guard() {
                    return Err(EXPIRED);
                }
                lists.pending = Some(p);
                text
            }
            2 => {
                let p = lists.pending.as_ref().ok_or(EXPIRED)?;
                if !self.check
                    && !win.confirm(&format!(
                        "Ouvrir ce fichier dans le volet et remplacer la sélection active ?\n{}",
                        p.view.description
                    ))
                {
                    lists.pending = None;
                    return Err("Ouverture annulée.");
                }
                if !p.simulation {
                    let columns = layout::access(
                        &work::local(self.check)?,
                        role,
                        &p.view.table.headers,
                        None,
                        guard,
                    )?;
                    lists.pending.as_mut().ok_or(EXPIRED)?.view.layout = columns;
                }
                lists.open(guard)?
            }
            3 => {
                lists.pending = None;
                "Sélection annulée. Les listes ouvertes sont conservées.".into()
            }
            4 | 5 => lists.close(op == 5)?,
            12 => {
                let view = lists.view()?;
                form = serde_json::to_string(&view.map).map_err(|_| BAD)?;
                view.mapping(&view.map)
            }
            13 => {
                let map: Overrides = serde_json::from_str(input).map_err(|_| help(13))?;
                let view = lists.view()?;
                mapping::validate(&view.table.headers, &map)?;
                let text = format!("Aperçu des correspondances\r\n{}", view.mapping(&map));
                form = raw.clone();
                lists.proposal = Some((raw.clone(), map, Instant::now()));
                text
            }
            14 => {
                let (v, map, at) = lists.proposal.take().ok_or(EXPIRED)?;
                if v != raw || at.elapsed() >= Duration::from_secs(300) {
                    return Err(EXPIRED);
                }
                if !self.check&&!win.confirm("Appliquer à la liste affichée uniquement ? Les réglages du portail restent inchangés."){return Err("Modification annulée.")}
                if !guard() || at.elapsed() >= Duration::from_secs(300) {
                    return Err(EXPIRED);
                }
                let view = lists.view()?;
                view.map = map;
                format!("Correspondances appliquées\r\n{}", view.mapping(&view.map))
            }
            15 => {
                let choice = files::Selection::ExportList.path(win, input, self.check)?;
                if !guard() {
                    return Err(EXPIRED);
                }
                let input = choice.as_str();
                let ext = Path::new(input)
                    .extension()
                    .and_then(|s| s.to_str())
                    .ok_or(help(15))?
                    .to_ascii_lowercase();
                if !matches!(ext.as_str(), "xlsx" | "csv") {
                    return Err(help(15));
                }
                let path = metrics::file_path(input, &ext)?;
                let view = lists.view()?;
                if self.check||!win.confirm(&format!("Créer un fichier en clair de {} ligne(s), sans anonymisation ?\n{}\n{input}",view.indices.len(),view.description)){return Err("Export annulé.")}
                if !guard() {
                    return Err(EXPIRED);
                }
                let bytes = view.table.export(&view.indices, &ext)?;
                team::write_checked(path, &bytes, false, || {
                    if guard() { Ok(()) } else { Err(EXPIRED) }
                })?;
                format!("{} ligne(s) exportées.", view.indices.len())
            }
            17 => {
                if lists.simulation.is_some()
                    && !self.check
                    && !win
                        .confirm("Remplacer la simulation et son panier par les tickets fictifs ?")
                {
                    return Err("Simulation conservée.");
                }
                if !guard() {
                    return Err(EXPIRED);
                }
                let view = View::demo(&metrics::day())?;
                let output = view.page(0)?;
                lists.simulation = Some(view);
                output
            }
            18..=21 => lists.view()?.demo_report(op, input)?,
            22..=25 => {
                if lists.simulation.is_some() {
                    return Err(retained::SIM);
                }
                let cache = retained::Cache::open(&work::local(self.check)?, role)?;
                let confirm = |msg: &str| -> Local<()> {
                    if !self.check && !win.confirm(msg) {
                        return Err("Opération annulée.");
                    }
                    if guard() { Ok(()) } else { Err(EXPIRED) }
                };
                match op {
                    22 => cache.state()?,
                    23 => {
                        let v = lists.file.as_ref().ok_or(MISSING)?;
                        confirm(&format!(
                            "Conserver les {} lignes de {} sur ce poste, y compris les lignes hors sélection ?\nCette copie chiffrée remplace le dernier relevé importé. Ne conservez aucun fichier sensible.",
                            v.table.rows().len(),
                            v.name
                        ))?;
                        cache.save(v, guard)?;
                        cache.state()?
                    }
                    24 => {
                        let copy = cache.load()?;
                        confirm(&format!(
                            "{}\nRemplacer la liste affichée et son panier par cette copie ?",
                            copy.label()
                        ))?;
                        let mut restored = copy.open()?;
                        restored.layout = layout::access(
                            &work::local(self.check)?,
                            role,
                            &restored.table.headers,
                            None,
                            guard,
                        )?;
                        let page = restored.page(0)?;
                        if !guard() {
                            return Err(EXPIRED);
                        }
                        lists.file = Some(restored);
                        page
                    }
                    _ => {
                        confirm(
                            "Effacer les deux copies hors connexion de ce profil ? Le fichier original et la vue en mémoire restent intacts.",
                        )?;
                        cache.clear(guard)?;
                        "Copies hors connexion effacées.".into()
                    }
                }
            }
            _ => lists.read(op, input)?,
        };
        if !guard() {
            *lists = Default::default();
            return Err(EXPIRED);
        }
        win.set(ENTRY, &form);
        win.set(OUTPUT, &result);
        win.status(if lists.simulation.is_some() {
            "Simulation isolée • aucun accès aux fiches."
        } else {
            "La vue se ferme en quittant ce volet. Les copies hors connexion sont séparées."
        });
        Ok(())
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn demo_public_conversations_include_dates_solutions_and_scope() {
        let mut v = View::demo("2024-03-01").unwrap();
        assert_eq!(v.conversation(0).unwrap().rows.len(), 3);
        assert!(v.demo_report(18, "0").is_err());
        assert!(v.demo_report(18, "61").is_err());
        assert!(v.demo_report(18, "4").unwrap().contains("Solution •"));
        assert!(!v.demo_report(18, "1").unwrap().contains("Solution •"));
        let all = v.demo_report(21, "").unwrap();
        assert!(
            all.contains("\r\n60 ticket(s) sur 60 • 260 passage(s)") && all.contains("Clos • 10")
        );
        let only = v
            .demo_report(20, "diagnostic;2024-02-27;2024-02-27")
            .unwrap();
        assert!(
            only.contains("\r\n2 ticket(s) sur 60")
                && only.contains("#1 •")
                && only.contains("#31 •")
        );
        assert!(
            v.demo_report(19, "minutes;2024-02-29;2024-02-29")
                .unwrap()
                .contains("\r\n30 ticket(s) sur 60")
        );
        assert!(
            v.demo_report(20, "minutes")
                .unwrap()
                .contains("\r\n10 ticket(s) sur 60 • 10 passage(s)")
        );
        assert!(
            v.demo_report(20, "durée")
                .unwrap()
                .contains("\r\n0 ticket(s) sur 60 • 0 passage(s)")
        );
        assert!(v.demo_report(19, ";2024-02-30;").is_err());
        v.table.add(&[1, 2]).unwrap();
        v.search("", true).unwrap();
        assert!(
            v.demo_report(21, "")
                .unwrap()
                .contains("\r\n2 ticket(s) sur 2")
        );
        v.tasks = None;
        assert_eq!(v.demo_report(18, "1"), Err(NO_DEMO));
        assert_eq!(v.demo_report(20, ""), Err(NO_DEMO));
    }

    use base64::{Engine, engine::general_purpose::STANDARD};
    #[test]
    fn lists_strict_csv_vs_published() {
        let f: serde_json::Value =
            serde_json::from_str(include_str!("../../../parity/lists.json")).unwrap();
        for (i, c) in f["cases"].as_array().unwrap().iter().enumerate() {
            let bytes = STANDARD.decode(c["bytes"].as_str().unwrap()).unwrap();
            let result = decode(&bytes);
            if c["invalid"] == true {
                assert!(result.is_err(), "cas {i}");
                continue;
            }
            let (l, _) = result.unwrap();
            assert_eq!(serde_json::json!(l.headers), c["headers"]);
            assert_eq!(serde_json::json!(l.rows()), c["rows"]);
            assert_eq!(c["complete"], false);
        }
        assert!(decode(&[0xff, 0xfe, 0, 0, 0, 0]).is_err());
        assert!(decode(&[0xff, 0xfe, b'A']).is_err());
    }
    #[test]
    fn lists_changed_expired_cancelled_and_overlay() {
        let path = std::env::temp_dir().join(format!("glpi-{}.csv", team::guid().unwrap()));
        team::write(&path, b"ID;Titre\n41;Panne\n42;Note", false).unwrap();
        let load = |s| Pending::prepare(&path, s).unwrap();
        let mut l = Lists {
            pending: Some(load(false)),
            ..Default::default()
        };
        let pending = l.pending.as_ref().unwrap();
        assert!(pending.current(pending.since + Duration::from_secs(1199)));
        assert!(!pending.current(pending.since + Duration::from_secs(1200)));
        l.open(|| true).unwrap();
        l.read(9, "2").unwrap();
        l.pending = Some(load(true));
        team::write(&path, b"ID;Titre\n43;Test", true).unwrap();
        assert!(l.open(|| true).is_err());
        assert!(l.simulation.is_none());
        l.pending = Some(load(true));
        assert!(l.open(|| false).is_err());
        assert!(l.open(|| true).is_err());
        let mut old = load(true);
        old.since -= Duration::from_secs(1201);
        l.pending = Some(old);
        assert!(l.open(|| true).is_err());
        l.pending = Some(load(true));
        l.open(|| true).unwrap();
        assert!(l.read(10, "").unwrap().contains("0 sélectionnée"));
        assert!(l.close(false).is_err());
        l.close(true).unwrap();
        assert!(l.read(10, "").unwrap().contains("42 | Note"));
        assert!(l.read(8, "1;2").is_err());
        l.close(false).unwrap();
        assert!(l.view().is_err());
        std::fs::remove_file(path).unwrap()
    }
}
