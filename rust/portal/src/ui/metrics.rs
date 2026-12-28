//! Native commands. Preview holds the parsed payload, never a path that
//! would be re-read after confirmation. The workspace lock is released while
//! displaying a modal dialog and reacquired to compare the complete input.
use super::{Browser, Role, Window, policy, wide, work};
use crate::{
    analytics::*,
    boards::{self, Board, Deck, Layout},
    harvest::Run,
    queries::{self, Pack, Query},
    signals::{METRICS, Sample},
    team,
    workspace::Store,
};
use std::fmt::Write;
use std::path::{Component, Path, Prefix};
use windows_sys::Win32::Storage::FileSystem::GetDriveTypeW;
const FILE: &str = "Chemin local absolu d’un fichier JSON sur disque fixe. L’import affiche un bilan avant confirmation. L’export en clair exige un nouveau nom.";
mod report;
const PROBES: &str = "total, active, new, processing, pending, resolved, closed, unknown-status";
pub(super) fn help(op: usize) -> &'static str {
    match op {
        125..=127 => {
            "Dans Tableau actif, relevez sa révision et les identifiants des indicateurs. Saisissez la révision puis chaque identifiant dans l’ordre du rapport, séparés par des points-virgules. Seuls ces indicateurs seront inclus."
        }
        12 => "Sites, identifiants et effectifs. Décalage facultatif, par pages de 50.",
        13 => {
            "Identifiant du site ; people ou workstations ; début ; fin ; nombre ; référence facultative ; révision pour remplacer. Dates AAAA-MM-JJ incluses."
        }
        14 => "Identifiant du site ; unité ; date de début ; révision de l’inventaire.",
        17 => {
            "people ou workstations ; cohorte facultative. Exemple • people;active. Le lieu doit correspondre exactement à un seul site."
        }
        18 => "Toutes les requêtes locales, avec leur identifiant.",
        19 => {
            "Identifiant de la requête ; décalage facultatif. Affiche sa définition et 50 lignes à la fois."
        }
        20 => "Colonnes de la collecte et champs de filtre disponibles.",
        21 => {
            "Nom ; cohorte ; count ou percent ; texte du titre facultatif. Pour modifier, ajouter ; identifiant ; révision. Exemple • Écrans;active;percent;écran"
        }
        22 => "Identifiant de la requête ; révision de la bibliothèque.",
        25 => {
            "Identifiant de la requête ; nouveau chemin JSON absolu. Seuls les numéros et résultats sont exportés en clair."
        }
        26 => "Identifiant d’une requête à ajouter au tableau actif.",
        27 => PROBES,
        28 => "Tableau actif, indicateurs, identifiants et historique.",
        29 => "Nom du nouveau tableau personnel.",
        30 => "Identifiant du tableau à activer ; nouveau nom facultatif ; révision si renommage.",
        31 | 32 => "Annuler ou rétablir la dernière modification des tableaux personnels.",
        36 => "Composition des diapositives du tableau actif.",
        37 => {
            "Révision ; fichier JSON local de présentation ou retirer. Les indicateurs référencés doivent exister."
        }
        38 => {
            "Titre ; identifiants des indicateurs séparés par des points-virgules. Une diapositive de 1 à 10 lignes."
        }
        39 => {
            "Identifiant du widget ; révision du tableau. Retirez d’abord les diapositives qui le citent."
        }
        40 => "Nom de la cohorte à ajouter au tableau actif.",
        41 => {
            "Cohorte ; count ou percent ; texte du titre facultatif. Exemple • active;count;écran"
        }
        42 => {
            "Garder ID, titre, statut, date d’ouverture et affectations en mémoire pour comparer les collectes. Jusqu’à 120 relevés ou 64 Mio. Les plus anciens non épinglés sont écartés. Effacer ou se déconnecter supprime tout."
        }
        43 => "Relevés de cette session uniquement.",
        44 => "Numéro du relevé ; décalage facultatif. Lecture de 50 lignes.",
        45 => "Numéro du relevé ; oui ou non. L’épinglage ne survit pas à la session.",
        46..=48 => "Numéro du relevé antérieur ; numéro suivant ; décalage facultatif.",
        49 => "Numéro du ticket.",
        50 | 51 => {
            "Dernier numéro ; nombre de relevés (1 à 120) ; décalage. Facultatif, 30 relevés par défaut. Pages de 20."
        }
        52 => "Numéro du relevé ; cohorte ; décalage facultatif.",
        53 => {
            "Numéro du relevé ; nouveau chemin local absolu .csv. Contient les identifiants, titres, statuts et dates en clair."
        }
        54 => {
            "Numéro du relevé antérieur ; numéro suivant ; décalage facultatif. Utilise les colonnes technicien et groupe de techniciens."
        }
        55 => {
            "Relevé antérieur ; suivant ; numéro du transfert ; décalage facultatif. Seuls les tickets présents dans la collecte actuelle sont affichés."
        }
        _ => FILE,
    }
}
pub(super) fn day() -> String {
    let mut time = Default::default();
    unsafe { windows_sys::Win32::System::SystemInformation::GetLocalTime(&mut time) };
    format!("{:04}-{:02}-{:02}", time.wYear, time.wMonth, time.wDay)
}
fn path(raw: &str) -> Result<&Path> {
    file_path(raw, "json")
}
pub(super) fn file_path<'a>(raw: &'a str, extension: &str) -> Result<&'a Path> {
    let error = match extension {
        "csv" => help(53),
        "ics" | "html" | "txt" => "Chemin absolu avec l’extension attendue sur un disque local.",
        _ => FILE,
    };
    let p = Path::new(raw);
    let Some(Component::Prefix(prefix)) = p.components().next() else {
        return Err(FILE);
    };
    let Prefix::Disk(letter) = prefix.kind() else {
        return Err(FILE);
    };
    if !p.is_absolute()
        || raw.len() > 235
        || raw[2..].contains([':', '\0', '\r', '\n'])
        || !p
            .extension()
            .is_some_and(|x| x.eq_ignore_ascii_case(extension))
        || p.components().any(|c| matches!(c, Component::ParentDir))
    {
        return Err(error);
    }
    let leaf = p
        .file_name()
        .and_then(|f| f.to_str())
        .ok_or(FILE)?
        .split('.')
        .next()
        .unwrap_or("")
        .trim()
        .to_ascii_uppercase();
    if leaf.is_empty()
        || matches!(
            leaf.as_str(),
            "CON" | "PRN" | "NUL" | "AUX" | "CONIN$" | "CONOUT$"
        )
        || ["COM", "LPT"].iter().any(|prefix| {
            leaf.strip_prefix(prefix).is_some_and(|tail| {
                matches!(
                    tail,
                    "0" | "1" | "2" | "3" | "4" | "5" | "6" | "7" | "8" | "9" | "¹" | "²" | "³"
                )
            })
        })
    {
        return Err(FILE);
    }
    let root = wide(&format!("{}:\\", letter as char));
    if unsafe { GetDriveTypeW(root.as_ptr()) } != 3 {
        return Err(FILE);
    }
    team::directory(p.parent().ok_or(FILE)?)?;
    Ok(p)
}
fn read<T: serde::de::DeserializeOwned>(p: &str, max: usize) -> Result<T> {
    parse(&team::read(path(p)?, max)?, max)
}
fn revision(s: &str, book: &Book) -> Result<()> {
    if s.parse::<u64>().ok() != Some(book.revision) {
        return Err(STALE);
    }
    Ok(())
}
fn offset(s: &str) -> Result<usize> {
    if s.is_empty() {
        Ok(0)
    } else {
        s.parse().map_err(|_| INVALID)
    }
}
fn value(v: Option<f64>) -> String {
    v.map(|x| format!("{x:.2}"))
        .unwrap_or_else(|| "indisponible".into())
}
fn find<'a>(book: &'a Book, id: &str) -> Result<&'a Query> {
    book.queries
        .iter()
        .find(|q| q.id.eq_ignore_ascii_case(id))
        .ok_or("Requête absente.")
}
fn show<T: serde::Serialize>(v: &T) -> Result<String> {
    String::from_utf8(bytes(v, 100_000)?).map_err(|_| INVALID)
}
fn places(st: &Store) -> Sites {
    st.atlas()
        .places
        .iter()
        .map(|p| (site_id(&p.id), p.name.clone()))
        .collect()
}
pub(super) struct Context<'a> {
    pub win: &'a Window,
    pub browser: &'a Browser,
    pub check: bool,
    pub role: Role,
    pub scope: &'a [[String; 2]],
    pub run: &'a Run,
    pub sample: &'a Sample,
    pub day: &'a str,
}
struct Plan {
    output: String,
    export: Option<(String, Vec<u8>)>,
}
impl Context<'_> {
    pub fn history(
        &self,
        h: &mut crate::history::History,
        seq: u64,
        captured: u64,
        op: usize,
        input: &str,
    ) -> Result<String> {
        self.sample.cohort("total")?;
        let key = scope(self.browser.site.home(), self.role, self.scope)?;
        h.ensure(&key)?;
        if policy::blocked() || self.role != policy::profile().active() {
            return Err(STALE);
        }
        match op {
            42 => h.capture_run(&key, seq, captured, self.day, self.run),
            54 | 55 => h.flows(op, input, self.run.entries()),
            53 => {
                let (id, file) = input.split_once(';').ok_or(help(53))?;
                let data = h.csv(id.trim().parse().map_err(|_| INVALID)?)?;
                let page = self.browser.current().ok_or(STALE)?;
                if self.check||!self.win.confirm(&format!("Créer un CSV en clair du relevé {id} avec les titres, numéros, statuts et dates ?\n{file}")){return Err("Export annulé.")}
                if policy::blocked()
                    || self.role != policy::profile().active()
                    || self.browser.current() != Some(page)
                {
                    return Err(STALE);
                }
                team::write(file_path(file.trim(), "csv")?, &data, false)?;
                Ok("Relevé exporté en CSV.".into())
            }
            _ => h.command(op, input),
        }
    }
    pub fn command(&self, op: usize, input: &str) -> Result<String> {
        self.sample.cohort("total")?;
        let key = scope(self.browser.site.home(), self.role, self.scope)?;
        let page = self.browser.current().ok_or(STALE)?;
        let open = || {
            if policy::blocked()
                || policy::profile().active() != self.role
                || self.browser.current() != Some(page)
            {
                return Err(STALE);
            }
            Store::open(
                &work::local(self.check)?,
                self.browser.site.home(),
                self.role,
            )
        };
        let store = open()?;
        if (64..76).contains(&op) {
            let before = store.records(self.role, &key)?;
            drop(store);
            let mut next = before.clone();
            let crate::harvest::records::Plan { output, export } =
                self.run.records(&mut next, op, input.trim())?;
            next.validate(&key)?;
            let changed = before != next;
            if changed || export.is_some() {
                let prompt = if let Some((file, _)) = &export {
                    file_path(file, "csv")?;
                    format!("Créer un nouveau fichier en clair ?\n{file}\n{output}")
                } else {
                    format!("Enregistrer sur ce poste la modification du relevé ?\n{output}")
                };
                if self.check
                    || prompt.len() > 5000
                    || prompt.lines().count() > 25
                    || prompt
                        .chars()
                        .any(|c| matches!(c,'\0'|'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
                    || !self.win.confirm(&prompt)
                {
                    return Err("Opération annulée. Aucune modification.");
                }
                let store = open()?;
                if store.records(self.role, &key)? != before {
                    return Err(STALE);
                }
                if let Some((file, data)) = export {
                    team::write(file_path(&file, "csv")?, &data, false)?;
                } else {
                    store.save_records(self.role, &before, next)?;
                }
            }
            return Ok(format!(
                "Relevé • réglages R{} • {}\r\n{output}",
                before.revision + u64::from(changed),
                self.day
            ));
        }
        let before = store.analytics(self.role, &key)?;
        let sites = places(&store);
        drop(store);
        if self.check && matches!(op,15|16|23..=25|33..=35|37) {
            return Err(FILE);
        }
        let mut book = before.clone();
        let Plan { output, mut export } = Model {
            run: self.run,
            sample: self.sample,
            day: self.day,
        }
        .prepare(&mut book, &sites, op, input.trim())?;
        book.validate(&key)?;
        if op == 85 {
            use windows_sys::Win32::UI::{
                Controls::EM_SETSEL,
                WindowsAndMessaging::{SendMessageW, WM_COPY},
            };
            let n = output.split(';').count();
            if self.check||!self.win.confirm(&format!("Copier {n} numéro(s) de la sélection ({input}) dans le presse-papiers Windows ?")){return Err("Copie annulée.")}
            if open()?.analytics(self.role, &key)? != before
                || self.win.get(super::ENTRY) != input
                || self.win.selected(super::OPTION) != op
            {
                return Err(STALE);
            }
            let target = self.win.item(super::OUTPUT);
            self.win.set(super::OUTPUT, &output);
            if self.win.get(super::OUTPUT) != output {
                return Err("La liste dépasse la capacité de la fenêtre.");
            }
            unsafe {
                SendMessageW(target, EM_SETSEL, 0, -1);
                SendMessageW(target, WM_COPY, 0, 0);
            }
            return Ok(format!("Copie demandée • {n} numéro(s)\r\n{output}"));
        }
        let test_report = self.check
            && matches!(op, 126 | 127)
            && self.browser.site.home() == crate::fixture::HOME;
        if matches!(op, 126 | 127) {
            if self.check && !test_report {
                return Err(FILE);
            }
            let (ext, name, filter) = if op == 126 {
                ("html", "GLPI-rapport.html", "Rapport HTML\0*.html\0")
            } else {
                ("csv", "GLPI-rapport.csv", "Rapport CSV\0*.csv\0")
            };
            let chosen = if test_report {
                std::env::current_dir().map_err(|_| FILE)?.join(name)
            } else {
                match super::files::dialog(self.win, Some(ext), name, filter) {
                    Ok(path) => path,
                    Err("Choix annulé.") => return Err("Export annulé."),
                    Err(e) => return Err(e),
                }
            };
            let file = chosen.to_str().ok_or(FILE)?;
            file_path(file, ext)?;
            export.as_mut().ok_or(INVALID)?.0 = file.to_owned();
        }
        let write = before != book;
        if write || export.is_some() {
            let prompt = if let Some((file, _)) = &export {
                format!("Créer un fichier en clair ?\n{file}\n{output}")
            } else {
                format!("Confirmer cette modification locale ?\n{output}")
            };
            if prompt.len() > 6000 || (!test_report && (self.check || !self.win.confirm(&prompt))) {
                return Err("Opération annulée. Aucune modification.");
            }
            let store = open()?;
            if op >= 76
                && (self.win.get(super::ENTRY) != input || self.win.selected(super::OPTION) != op)
            {
                return Err(STALE);
            }
            if places(&store) != sites || store.analytics(self.role, &key)? != before {
                return Err(STALE);
            }
            if let Some((file, data)) = export {
                if matches!(op, 126 | 127) {
                    let ext = if op == 126 { "html" } else { "csv" };
                    team::write_checked(file_path(&file, ext)?, &data, false, || {
                        if policy::blocked()
                            || policy::profile().active() != self.role
                            || self.role == Role::User
                            || self.browser.current() != Some(page)
                            || self.win.get(super::ENTRY) != input
                            || self.win.selected(super::PANEL) != super::COLLECT
                            || self.win.selected(super::OPTION) != op
                        {
                            return Err(STALE);
                        }
                        Ok(())
                    })?
                } else {
                    team::write(path(&file)?, &data, false)?;
                }
            } else {
                store.save_analytics(self.role, &before, book)?;
            }
        }
        Ok(format!(
            "Révision {} • relevé du {}\r\n{output}",
            before.revision + u64::from(write),
            self.day
        ))
    }
}
struct Model<'a> {
    run: &'a Run,
    sample: &'a Sample,
    day: &'a str,
}
impl Model<'_> {
    fn prepare(&self, b: &mut Book, sites: &Sites, op: usize, input: &str) -> Result<Plan> {
        if (125..=127).contains(&op) {
            return self.report(b, op, input);
        }
        if op >= 76 {
            return Ok(Plan {
                output: b.business_view(self.run, self.sample, op, input)?,
                export: None,
            });
        }
        let fields: Vec<_> = input.split(';').map(str::trim).collect();
        let get = |i: usize| fields.get(i).copied().unwrap_or("");
        let mut out = String::new();
        let mut export = None;
        let entries = self.run.entries();
        match op {
            12 => {
                let start = offset(input)?;
                let _ = writeln!(
                    out,
                    "{} sites • {} références • décalage {start}",
                    sites.len(),
                    b.inventory.entries.len()
                );
                for (id, name) in sites.iter().skip(start).take(50) {
                    let _ = writeln!(out, "{id} • {name}");
                }
                for e in b.inventory.entries.iter().skip(start).take(50) {
                    let _ = writeln!(
                        out,
                        "{} • {} • {} → {} • {} {} • {}",
                        e.site_id,
                        e.site_label,
                        e.from_date,
                        e.until_date,
                        e.count,
                        e.unit,
                        e.reference
                    );
                }
            }
            13 | 14 => {
                let pos = b
                    .inventory
                    .entries
                    .iter()
                    .position(|e| e.key() == (get(0).into(), get(1), get(2)));
                if op == 14 {
                    revision(get(3), b)?;
                    let row = b.inventory.entries.remove(pos.ok_or("Référence absente.")?);
                    out = format!(
                        "Retirer {} • {} {} du {} au {} ?",
                        row.site_label, row.count, row.unit, row.from_date, row.until_date
                    );
                } else {
                    if !(5..=7).contains(&fields.len()) {
                        return Err(help(op));
                    }
                    let mut matching = sites.iter().filter(|(id, _)| id == get(0));
                    let (_, name) = matching
                        .next()
                        .ok_or("Site inconnu dans la carte de cette installation.")?;
                    if matching.next().is_some() {
                        return Err(INVALID);
                    }
                    if pos.is_some() || !get(6).is_empty() {
                        revision(get(6), b)?
                    }
                    let row = Population {
                        site_id: get(0).into(),
                        site_label: name.clone(),
                        source_key: b.key.clone(),
                        unit: get(1).into(),
                        from_date: get(2).into(),
                        until_date: get(3).into(),
                        count: get(4).parse().map_err(|_| INVALID)?,
                        reference: get(5).into(),
                        unit_label: None,
                    };
                    let (next, [a, r, i]) = b.inventory.merge(
                        &b.key,
                        Inventory {
                            version: 1,
                            entries: vec![row],
                        },
                    )?;
                    b.inventory = next;
                    out = format!(
                        "{name} • {input}\r\nAjouts {a} • remplacements {r} • identiques {i}"
                    );
                }
            }
            15 => {
                let incoming: Inventory = read(input, LIMIT)?;
                let (next, [a, r, i]) = b.inventory.merge(&b.key, incoming)?;
                out = format!(
                    "Inventaire • {input}\r\nAjouts {a} • remplacements {r} • identiques {i} • total {}",
                    next.entries.len()
                );
                b.inventory = next;
            }
            16 => {
                out = format!(
                    "{} références datées avec sites et effectifs.",
                    b.inventory.entries.len()
                );
                export = Some((input.into(), bytes(&b.inventory, LIMIT)?));
            }
            17 => {
                if fields.len() > 2 {
                    return Err(help(op));
                }
                let probe = if get(1).is_empty() { "total" } else { get(1) };
                let idx = self.sample.cohort(probe)?;
                let c = b.inventory.coverage(
                    sites,
                    self.run.locations()?,
                    idx,
                    get(0),
                    self.day,
                    probe != "total",
                )?;
                let _ = writeln!(
                    out,
                    "{} tickets couverts sur {} • effectif {} • {} pour 100 ({})",
                    c.rows.len(),
                    idx.len(),
                    c.population,
                    value(rate(c.rows.len(), c.population)),
                    get(0)
                );
                for (name, n, count) in c.sites {
                    let _ = writeln!(
                        out,
                        "{name} • {n} tickets • {} pour 100",
                        value(count.and_then(|m| rate(n, m.into())))
                    );
                }
            }
            18 => {
                let _ = writeln!(out, "{} requêtes", b.queries.len());
                for q in &b.queries {
                    let _ = writeln!(
                        out,
                        "{} • {} • {} • {}",
                        q.id, q.name, q.base_probe, q.aggregate
                    );
                }
            }
            19 | 25 | 41 => {
                let draft;
                let q = if op == 41 {
                    if fields.len() > 3 {
                        return Err(help(op));
                    }
                    draft = Query::create(team::guid()?, "Aperçu", get(0), get(1), get(2))?;
                    &draft
                } else {
                    find(b, get(0))?
                };
                let a = q.evaluate(self.sample, entries)?;
                let _ = writeln!(
                    out,
                    "{} • {} {} • {} sur {} tickets",
                    q.name,
                    value(a.value),
                    q.aggregate,
                    a.rows.len(),
                    a.base
                );
                if op == 25 {
                    let ids: Vec<_> = a.rows.iter().map(|&i| entries[i].id).collect();
                    let data = serde_json::json!({"QueryId":q.id,"Value":a.value,"Aggregate":q.aggregate,"Base":a.base,"Ids":ids});
                    export = Some((get(1).into(), bytes(&data, LIMIT)?));
                } else {
                    let start = if op == 41 { 0 } else { offset(get(1))? };
                    for &i in a.rows.iter().skip(start).take(50) {
                        let e = &entries[i];
                        let _ = writeln!(out, "#{} • {}", e.id, e.title);
                    }
                    out.push_str(&show(q)?);
                }
            }
            20 => {
                out = format!(
                    "Colonnes • {}\r\nFiltres disponibles • role:title, role:status (equals, contains)\r\nCohortes • {PROBES}",
                    self.run.schema().join(", ")
                );
            }
            21 => {
                if !matches!(fields.len(), 3 | 4 | 6) {
                    return Err(help(op));
                }
                let id = if fields.len() == 6 {
                    revision(get(5), b)?;
                    find(b, get(4))?.id.clone()
                } else {
                    team::guid()?
                };
                let q = Query::create(id, get(0), get(1), get(2), get(3))?;
                let a = q.evaluate(self.sample, entries)?;
                out = format!(
                    "{} • {} • {} sur {} tickets\r\n{}",
                    q.name,
                    q.id,
                    a.rows.len(),
                    a.base,
                    show(&q)?
                );
                if let Some(old) = b.queries.iter_mut().find(|old| old.id == q.id) {
                    out = format!(
                        "Remplacer cette définition complète ?\r\n{}\r\nNouvelle définition\r\n{out}",
                        show(old)?
                    );
                    *old = q;
                } else {
                    b.queries.push(q)
                }
            }
            22 => {
                revision(get(1), b)?;
                let q = find(b, get(0))?;
                if b.journal.current.boards.iter().any(|board| {
                    board
                        .widgets
                        .iter()
                        .any(|w| w.source_key == format!("query:{}", q.id))
                }) {
                    return Err("Retirez d’abord les indicateurs associés à cette requête.");
                }
                out = format!("Supprimer la requête {} • {} ?", q.name, q.id);
                b.queries.retain(|q| !q.id.eq_ignore_ascii_case(get(0)));
            }
            23 => {
                let pack = Pack {
                    version: 1,
                    name: "Requêtes locales".into(),
                    description: String::new(),
                    exported_at: team::stamp(),
                    queries: b.queries.clone(),
                };
                pack.check()?;
                out = format!("{} requêtes avec leurs filtres.", pack.queries.len());
                export = Some((input.into(), bytes(&pack, queries::MAX)?));
            }
            24 => {
                let pack: Pack = read(input, queries::MAX)?;
                let (next, [a, i, c]) = pack.preview(&b.queries, team::guid)?;
                out =
                    format!("Pack • {input}\r\nAjouts {a} • identiques {i} • conflits copiés {c}");
                b.queries = next;
            }
            27 => {
                for (key, label) in &METRICS[..8] {
                    let _ = writeln!(
                        out,
                        "{key} • {label} • {}",
                        self.sample
                            .cohort(key)
                            .map(|ids| ids.len().to_string())
                            .unwrap_or_else(|_| "indisponible".into())
                    );
                }
            }
            28 => {
                let _ = writeln!(
                    out,
                    "Annulations {} • rétablissements {}",
                    b.journal.undo.len(),
                    b.journal.redo.len()
                );
                for board in &b.journal.current.boards {
                    let active = board.id == b.journal.current.active_board_id;
                    let _ = writeln!(
                        out,
                        "{} {} • {}",
                        if active { "▶" } else { " " },
                        board.id,
                        board.name
                    );
                    if !active {
                        continue;
                    }
                    for w in &board.widgets {
                        let key = &w.source_key;
                        let v = if let Some(id) = key.strip_prefix("query:") {
                            find(b, id)
                                .and_then(|q| q.evaluate(self.sample, entries))
                                .ok()
                                .and_then(|a| a.value)
                        } else {
                            self.sample.cohort(key).ok().map(|ids| ids.len() as f64)
                        };
                        let _ = writeln!(out, "  {} • {} • {} • {}", w.id, w.title, key, value(v));
                    }
                }
            }
            31 | 32 => {
                b.journal.step(op == 32)?;
                out = format!("Tableau • {}", b.journal.current.active()?.name);
            }
            35 => {
                out = format!(
                    "{} tableaux avec définitions, titres et identifiants.",
                    b.journal.current.boards.len()
                );
                export = Some((input.into(), bytes(&b.journal.current, boards::MAX)?));
            }
            36 => {
                out = show(&b.journal.current.active()?.presentation)?;
            }
            26 | 29 | 30 | 33 | 34 | 37..=40 => {
                let mut next = b.journal.current.clone();
                match op {
                    26 => {
                        let q = find(b, input)?;
                        next.active()?
                            .add(team::guid()?, &format!("query:{}", q.id), &q.name);
                    }
                    29 => {
                        next.active_board_id = team::guid()?;
                        next.boards
                            .push(Board::new(next.active_board_id.clone(), input));
                    }
                    30 => {
                        next.active_board_id = get(0).into();
                        if fields.len() > 1 {
                            revision(get(2), b)?;
                            next.active()?.name = get(1).into();
                        }
                    }
                    33 | 34 => {
                        let incoming: Layout = read(input, boards::MAX)?;
                        next = if op == 34 {
                            next.append(incoming, team::guid)?
                        } else {
                            incoming
                        };
                        for board in &next.boards {
                            for w in &board.widgets {
                                if let Some(id) = w.source_key.strip_prefix("query:") {
                                    find(b, id)?;
                                }
                            }
                        }
                    }
                    37 => {
                        revision(get(0), b)?;
                        next.active()?.presentation = if get(1) == "retirer" {
                            None
                        } else {
                            Some(read(get(1), boards::MAX)?)
                        };
                    }
                    38 => {
                        if !(2..=11).contains(&fields.len()) {
                            return Err(help(op));
                        }
                        let deck = next.active()?.presentation.get_or_insert_with(|| Deck {
                            version: 1,
                            slides: vec![],
                        });
                        let height = 1000 / (fields.len() as u32 - 1);
                        let mut items = Vec::new();
                        for (i, key) in fields[1..].iter().enumerate() {
                            items.push(boards::Item {
                                id: team::guid()?,
                                widget_id: key.to_string(),
                                x: 0,
                                y: height * i as u32,
                                width: 1000,
                                height,
                            });
                        }
                        deck.slides.push(boards::Slide {
                            id: team::guid()?,
                            title: get(0).into(),
                            items,
                        });
                    }
                    39 => {
                        revision(get(1), b)?;
                        let widgets = &mut next.active()?.widgets;
                        let pos = widgets.iter().position(|w| w.id == get(0)).ok_or(INVALID)?;
                        widgets.remove(pos);
                    }
                    40 => {
                        self.sample.cohort(input)?;
                        next.active()?.add(team::guid()?, input, input);
                    }
                    _ => return Err(INVALID),
                }
                let verb = if op == 33 {
                    "Remplacer la disposition actuelle"
                } else if op == 34 {
                    "Ajouter les tableaux"
                } else {
                    "Modifier les tableaux personnels"
                };
                let count = next.boards.len();
                let board = next.active()?;
                out = format!(
                    "{verb} • {input}\r\n{count} tableaux • {} • {} indicateurs • {} diapositives",
                    board.name,
                    board.widgets.len(),
                    board.presentation.as_ref().map_or(0, |p| p.slides.len())
                );
                b.journal.save(next)?;
            }
            _ => return Err(INVALID),
        }
        Ok(Plan {
            output: out.replace("\r\n", "\n").replace('\n', "\r\n"),
            export,
        })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn operator_edits_and_round_trips() {
        let mut run = Run::default();
        let columns = ["ID", "Titre", "Statut", "Lieu"].map(String::from);
        let rows = [vec![
            "42".into(),
            "Écran".into(),
            "Nouveau".into(),
            "Nord".into(),
        ]];
        run.page(&columns, &rows, Some(1), false).unwrap();
        run.detail(42, &[], false).unwrap();
        run.page(&columns, &rows, Some(1), false).unwrap();
        let sample = run.sample(1, true).unwrap();
        let model = Model {
            run: &run,
            sample: &sample,
            day: "2024-02-29",
        };
        let site = "a".repeat(32);
        let sites = vec![(site.clone(), "Nord".to_owned())];
        let mut local = Book::new("source");
        let preview = |b: &mut Book, op, input: &str| model.prepare(b, &sites, op, input);
        let row = format!("{site};people;2024-02-01;2024-02-29;25;Fictif");
        preview(&mut local, 13, &row).unwrap();
        assert!(preview(&mut local, 13, &row).is_err());
        assert!(
            preview(&mut local, 17, "people")
                .unwrap()
                .output
                .contains("4.00 pour 100")
        );
        preview(&mut local, 21, "Incidents;active;count;écran").unwrap();
        let id = local.queries[0].id.clone();
        assert!(preview(&mut local, 19, &id).unwrap().output.contains("#42"));
        let data = preview(&mut local, 25, &format!("{id};sortie"))
            .unwrap()
            .export
            .unwrap()
            .1;
        let result = String::from_utf8(data).unwrap();
        assert!(result.contains("42") && !result.contains("Écran"));
        preview(&mut local, 29, "Suivi").unwrap();
        let board = local.journal.current.active_board_id.clone();
        preview(&mut local, 26, &id).unwrap();
        let widget = local.journal.current.active().unwrap().widgets[0]
            .id
            .clone();
        preview(&mut local, 38, &format!("File;{widget}")).unwrap();
        assert!(
            preview(&mut local, 36, "")
                .unwrap()
                .output
                .contains(&widget)
        );
        assert!(preview(&mut local, 39, &format!("{widget};0")).is_err());
        assert!(preview(&mut local, 22, &format!("{id};0")).is_err());
        assert!(preview(&mut local, 30, &format!("{board};Renommé;9")).is_err());
        preview(&mut local, 30, &format!("{board};Renommé;0")).unwrap();
        preview(&mut local, 31, "").unwrap();
        preview(&mut local, 32, "").unwrap();
        assert!(
            preview(&mut local, 28, "")
                .unwrap()
                .output
                .contains("Renommé")
        );
        let dir = std::env::temp_dir().join(team::guid().unwrap());
        std::fs::create_dir(&dir).unwrap();
        let mut other = Book::new("source");
        for (export, import) in [(16, 15), (23, 24), (35, 33)] {
            let file = dir.join(format!("pack-{export}.json"));
            let p = file.to_str().unwrap();
            let bytes = preview(&mut local, export, p).unwrap().export.unwrap().1;
            team::write(&file, &bytes, false).unwrap();
            preview(&mut other, import, p).unwrap();
            other.validate("source").unwrap();
            if import == 33 {
                assert_eq!(local.journal.current, other.journal.current);
                preview(&mut other, 34, p).unwrap();
                assert_eq!(other.journal.current.boards.len(), 4);
            }
        }
        assert_eq!(local.inventory, other.inventory);
        assert_eq!(local.queries, other.queries);
        preview(&mut local, 37, "0;retirer").unwrap();
        preview(&mut local, 39, &format!("{widget};0")).unwrap();
        preview(&mut local, 22, &format!("{id};0")).unwrap();
        preview(&mut local, 14, &format!("{site};people;2024-02-01;0")).unwrap();
        assert!(local.queries.is_empty() && local.inventory.entries.is_empty());
        std::fs::remove_dir_all(dir).unwrap();
    }
    #[test]
    fn local_json_paths_only() {
        for name in [
            r"..\data.json",
            r"C:\a\..\data.json",
            r"C:\data:alt.json",
            r"C:\nul.json",
            r"\\host\share\x.json",
            r"\\?\C:\x.json",
            r"C:\fake.csv",
        ] {
            assert!(path(name).is_err(), "{name}");
        }
        let dir = std::env::temp_dir().join(team::guid().unwrap());
        std::fs::create_dir(&dir).unwrap();
        let file = dir.join("fictif.json");
        let p = path(file.to_str().unwrap()).unwrap();
        team::write(p, b"{}", false).unwrap();
        assert!(team::write(p, b"[]", false).is_err());
        assert_eq!(team::read(p, 20).unwrap(), b"{}");
        std::fs::remove_dir_all(dir).unwrap();
    }
}
