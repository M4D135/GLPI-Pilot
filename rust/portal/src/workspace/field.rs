//! Preparation intentions only. Never change stock or submit to GLPI.
use super::*;
use std::collections::{BTreeMap, BTreeSet};
use std::fmt::Write as _;
const BAD: &str = "Vérifiez la préparation, les références et les quantités.";
pub const STALE: &str = "Préparation périmée ou contexte modifié. Rouvrez la fiche.";
const CLOSED: &str = "La préparation est fermée.";
const ARCHIVE: &str = "Archivez une référence ou une catégorie au lieu de la retirer.";
const MAX: usize = 8 * 1024 * 1024;
fn text(s: &str, n: usize, required: bool) -> bool {
    (!required || !s.trim().is_empty())
        && s.encode_utf16().count() <= n
        && !s
            .chars()
            .any(|c| matches!(c,'\0'|'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
}
fn key(s: &str) -> bool {
    !s.is_empty()
        && s.len() <= 100
        && s.bytes()
            .all(|c| c.is_ascii_alphanumeric() || b"-_.".contains(&c))
}
fn unit(s: &str) -> bool {
    matches!(s, "piece" | "metre" | "lot")
}
fn quantity(s: &str) -> Result<u64> {
    let s = s.trim().replace(',', ".");
    let (a, b) = s.split_once('.').unwrap_or((&s, ""));
    let b = b.trim_end_matches('0');
    if a.is_empty() || b.len() > 3 || !a.bytes().chain(b.bytes()).all(|d| d.is_ascii_digit()) {
        return Err(BAD);
    }
    format!("{a}{b:0<3}")
        .parse::<u64>()
        .ok()
        .filter(|v| *v <= 10_000_000)
        .ok_or(BAD)
}
fn amount(v: u64) -> String {
    format!("{}.{:03}", v / 1000, v % 1000)
        .trim_end_matches('0')
        .trim_end_matches('.')
        .into()
}
fn check(n: u64, p: u64, u: &str) -> Result<()> {
    if !unit(u)
        || n == 0
        || n > 10_000_000
        || p > n
        || u != "metre" && (!n.is_multiple_of(1000) || !p.is_multiple_of(1000))
    {
        return Err(BAD);
    }
    Ok(())
}
#[derive(Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Category {
    id: String,
    name: String,
    archived: bool,
}
#[derive(Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Reference {
    id: String,
    category_id: String,
    code: String,
    label: String,
    unit: String,
    note: String,
    archived: bool,
}
#[derive(Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Catalogue {
    schema_version: u32,
    categories: Vec<Category>,
    references: Vec<Reference>,
}
impl Catalogue {
    fn defaults() -> Result<Self> {
        serde_json::from_str(include_str!("materials.json")).map_err(|_| BAD)
    }
    fn validate(&self) -> Result<()> {
        if self.schema_version != 1 || self.categories.len() > 100 || self.references.len() > 2000 {
            return Err(BAD);
        }
        let mut categories = BTreeSet::new();
        let mut refs = BTreeSet::new();
        for c in &self.categories {
            if !key(&c.id) || !text(&c.name, 120, true) || !categories.insert(&c.id) {
                return Err(BAD);
            }
        }
        for r in &self.references {
            if !key(&r.id)
                || !refs.insert(&r.id)
                || !categories.contains(&r.category_id)
                || !text(&r.label, 180, true)
                || !text(&r.code, 100, false)
                || !text(&r.note, 2000, false)
                || !unit(&r.unit)
            {
                return Err(BAD);
            }
        }
        Ok(())
    }
    fn replaces(&self, old: &Self) -> Result<()> {
        self.validate()?;
        if old
            .categories
            .iter()
            .any(|a| !self.categories.iter().any(|b| b.id == a.id))
            || old
                .references
                .iter()
                .any(|a| !self.references.iter().any(|b| b.id == a.id))
        {
            return Err(ARCHIVE);
        }
        Ok(())
    }
    fn active(&self, id: &str) -> Result<(&Reference, &Category)> {
        let r = self
            .references
            .iter()
            .find(|r| r.id == id && !r.archived)
            .ok_or(BAD)?;
        let c = self
            .categories
            .iter()
            .find(|c| c.id == r.category_id && !c.archived)
            .ok_or(BAD)?;
        Ok((r, c))
    }
    fn list(&self) -> String {
        let mut out = format!(
            "{} catégories • {} références\r\nSuggestions génériques, disponibilité et compatibilité à vérifier.",
            self.categories.len(),
            self.references.len()
        );
        for v in &self.references {
            let flag = if self.active(&v.id).is_ok() {
                ""
            } else {
                " • archivée"
            };
            write!(
                out,
                "\r\n{} • {} • {} • {}{flag}",
                v.id, v.label, v.unit, v.note
            )
            .unwrap()
        }
        out
    }
}
#[derive(Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Line {
    id: String,
    reference: String,
    label: String,
    code: String,
    category: String,
    unit: String,
    planned: u64,
    prepared: u64,
    reusable: bool,
    note: String,
}
impl Line {
    fn create(c: &Catalogue, id: &str, n: u64, p: u64, reusable: bool, note: &str) -> Result<Self> {
        let (r, category) = c.active(id)?;
        check(n, p, &r.unit)?;
        if !text(note, 2000, false) {
            return Err(BAD);
        }
        Ok(Self {
            id: team::guid()?,
            reference: r.id.clone(),
            label: r.label.clone(),
            code: r.code.clone(),
            category: category.name.clone(),
            unit: r.unit.clone(),
            planned: n,
            prepared: p,
            reusable,
            note: note.into(),
        })
    }
}
fn id_for(owner: &str) -> String {
    crate::document::hash(
        serde_json::to_vec(&["glpi-pilot.preparation.v1", "ticket", owner, ""]).expect("strings"),
    )[..32]
        .to_owned()
}
#[derive(Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Plan {
    number: u64,
    key: String,
    title: String,
    place: String,
    tech: String,
    group: String,
    lines: Vec<Line>,
    note: String,
    none: bool,
    revision: u64,
}
impl Plan {
    fn id(&self) -> String {
        id_for(&self.key)
    }
    fn validate(&self) -> Result<()> {
        if self.number == 0
            || self.key.len() != 64
            || !self.key.bytes().all(|c| c.is_ascii_hexdigit())
            || !text(&self.title, 300, true)
            || !text(&self.place, 200, false)
            || !text(&self.note, 4000, false)
            || self.lines.len() > 100
            || self.none && !self.lines.is_empty()
        {
            return Err(BAD);
        }
        let mut ids = BTreeSet::new();
        for l in &self.lines {
            if !ids.insert(&l.id)
                || !key(&l.id)
                || !key(&l.reference)
                || !text(&l.label, 180, true)
                || !text(&l.code, 100, false)
                || !text(&l.category, 120, false)
                || !text(&l.note, 2000, false)
            {
                return Err(BAD);
            }
            check(l.planned, l.prepared, &l.unit)?
        }
        Ok(())
    }
    fn state(&self) -> (&'static str, &'static str) {
        if self.none {
            ("none", "Aucun matériel nécessaire")
        } else if self.lines.is_empty() {
            ("unspecified", "Matériel à préciser")
        } else if self.lines.iter().all(|l| l.prepared == l.planned) {
            ("ready", "Prêt à emporter")
        } else if self.lines.iter().any(|l| l.prepared > 0) {
            ("partial", "Préparation en cours")
        } else {
            ("to-prepare", "À préparer")
        }
    }
    fn show(&self) -> String {
        let mut out = format!(
            "#{} • {} • {}\r\n{} • {} • {}\r\n{}",
            self.number,
            self.title,
            self.state().1,
            self.place,
            self.tech,
            self.group,
            self.note
        );
        for (i, l) in self.lines.iter().enumerate() {
            write!(
                out,
                "\r\n{} • {} • {} • {} / {} {} • {} • {}",
                i + 1,
                l.reference,
                l.label,
                amount(l.prepared),
                amount(l.planned),
                l.unit,
                if l.reusable {
                    "réutilisable"
                } else {
                    "consommable"
                },
                l.note
            )
            .unwrap();
        }
        out
    }
    fn edit(&mut self, c: &Catalogue, op: usize, raw: &str) -> Result<()> {
        if op == 99 {
            let (mode, note) = raw.split_once(';').unwrap_or((raw, ""));
            self.none = match mode.trim() {
                "aucun" if self.lines.is_empty() => true,
                "normal" => false,
                _ => return Err(BAD),
            };
            self.note = note.into()
        } else {
            let fields = raw.splitn(5, ';').map(str::trim).collect::<Vec<_>>();
            let id = *fields.first().ok_or(BAD)?;
            let index = || {
                id.parse::<usize>()
                    .ok()
                    .and_then(|v| v.checked_sub(1))
                    .filter(|&v| v < self.lines.len())
                    .ok_or(BAD)
            };
            if op == 98 && fields.get(1) == Some(&"retirer") && fields.len() == 2 {
                let i = index()?;
                self.lines.remove(i);
            } else {
                let [_, n, p, r, ..] = fields.as_slice() else {
                    return Err(BAD);
                };
                let n = quantity(n)?;
                let p = quantity(p)?;
                let reuse = match *r {
                    "oui" => true,
                    "non" => false,
                    _ => return Err(BAD),
                };
                let note = fields.get(4).copied().unwrap_or("");
                if op == 97 {
                    let line = Line::create(c, id, n, p, reuse, note)?;
                    self.lines.push(line);
                    self.none = false
                } else {
                    let i = index()?;
                    let l = &mut self.lines[i];
                    check(n, p, &l.unit)?;
                    l.planned = n;
                    l.prepared = p;
                    l.reusable = reuse;
                    if fields.len() == 5 {
                        l.note = note.into()
                    }
                }
            }
        }
        self.validate()
    }
}
#[derive(Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Book {
    scope: String,
    catalogue: Catalogue,
    plans: BTreeMap<String, Plan>,
    revision: u64,
    brief: Option<(String, String)>,
}
impl Book {
    fn validate(&self, scope: &str) -> Result<()> {
        if self.scope != scope || self.plans.len() > 5000 {
            return Err(BAD);
        }
        self.catalogue.validate()?;
        for (id, p) in &self.plans {
            p.validate()?;
            if *id != p.id() || p.revision > self.revision {
                return Err(BAD);
            }
        }
        Ok(())
    }
    fn kits(&self, plan: &Plan, run: &Run) -> String {
        let mut recent = self
            .plans
            .values()
            .filter(|p| {
                p.key != plan.key
                    && !p.lines.is_empty()
                    && run
                        .entries()
                        .binary_search_by_key(&p.number, |v| v.id)
                        .is_ok()
            })
            .collect::<Vec<_>>();
        recent.sort_by_key(|p| std::cmp::Reverse(p.revision));
        let mut groups = Vec::<(Vec<(&str, u64)>, usize, &Plan)>::new();
        for p in recent.into_iter().take(100) {
            if p.lines.iter().any(|l| {
                !self
                    .catalogue
                    .active(&l.reference)
                    .is_ok_and(|(r, _)| r.unit == l.unit)
            }) {
                continue;
            }
            let mut k = p
                .lines
                .iter()
                .map(|l| (l.reference.as_str(), l.planned))
                .collect::<Vec<_>>();
            k.sort_by_key(|v| v.0);
            if let Some(g) = groups.iter_mut().find(|v| v.0 == k) {
                g.1 += 1
            } else {
                groups.push((k, 1, p))
            }
        }
        groups.sort_by_key(|g| std::cmp::Reverse(g.1));
        let mut out="Suggestions locales • disponibilité et compatibilité à vérifier. Aucun ajout automatique.".to_string();
        for (_, n, p) in groups.into_iter().take(6) {
            write!(out, "\r\n{n} préparation(s) • {}", p.title).unwrap();
            for l in &p.lines {
                write!(
                    out,
                    "\r\n{} • {} {}",
                    l.reference,
                    amount(l.planned),
                    l.unit
                )
                .unwrap()
            }
        }
        out
    }
}
impl Store {
    pub fn field(&self, role: Role, scope: &str) -> Result<Book> {
        require(role, false)?;
        if scope.len() != 64 || !scope.bytes().all(|c| c.is_ascii_hexdigit()) {
            return Err(BAD);
        }
        let path = self.root.join(format!("preparation-{scope}.v1"));
        let book: Book = if path.try_exists().map_err(|_| IO)? {
            decode(&path)?
        } else {
            Book {
                scope: scope.into(),
                catalogue: Catalogue::defaults()?,
                plans: BTreeMap::new(),
                revision: 0,
                brief: None,
            }
        };
        book.validate(scope)?;
        Ok(book)
    }
    pub fn save_field(
        &self,
        role: Role,
        before: &Book,
        next: &Book,
        guard: impl FnOnce() -> bool,
    ) -> Result<()> {
        if self.field(role, &before.scope)? != *before
            || before.revision.checked_add(1) != Some(next.revision)
        {
            return Err(STALE);
        }
        next.validate(&before.scope)?;
        let bytes = sealed(next)?;
        if bytes.len() > MAX {
            return Err("Préparations trop volumineuses. Écriture refusée.");
        }
        team::write_checked(
            &self.root.join(format!("preparation-{}.v1", before.scope)),
            &bytes,
            before.revision > 0,
            || if guard() { Ok(()) } else { Err(STALE) },
        )
    }
}
use crate::{harvest::Run, site::Site};
use std::time::{Duration, Instant};
pub const ACTIONS: &[&str] = &[
    "Matériel • préparations",
    "Matériel • ouvrir une fiche",
    "Matériel • ajouter une ligne",
    "Matériel • modifier une ligne",
    "Matériel • préciser les besoins",
    "Matériel • enregistrer la fiche…",
    "Matériel • fermer la fiche…",
    "Matériel • ouvrir le catalogue",
    "Matériel • enregistrer le catalogue…",
    "Matériel • sites et équipes",
    "Matériel • suggestions de kits",
    "Matériel • aperçu des fiches",
    "Matériel • exporter les fiches…",
    "Matériel • noter une demande d’impression…",
];
pub fn help(op: usize) -> &'static str {
    match op {
        128 => {
            "Comparer le brouillon ouvert à la version enregistrée par une autre fenêtre pour cette intervention."
        }
        129 | 130 => {
            "Relisez les deux versions, choisissez celle à conserver et confirmez. Aucune synchronisation automatique."
        }
        95 => {
            "Préparations des seuls tickets du dernier relevé vérifié. Saisissez des numéros séparés par des virgules pour restreindre la liste."
        }
        96 => "Numéro du ticket du relevé. La fiche reste ouverte trente minutes dans ce volet.",
        97 => {
            "Référence ; quantité prévue ; préparée ; réutilisable oui ou non ; note facultative. Exemple • cable-roll;2,125;1;non"
        }
        98 => {
            "Numéro de ligne ; quantité prévue ; préparée ; réutilisable oui ou non ; note facultative. Pour enlever, exemple • 1;retirer"
        }
        99 => {
            "Saisir normal ou aucun, suivi éventuellement d’un point-virgule et d’une note. Le choix aucun exige une liste vide."
        }
        100 => "Enregistrer le brouillon de préparation. Aucun mouvement de stock.",
        101 => "Fermer le brouillon ouvert sans changer les préparations enregistrées.",
        102 => {
            "Liste des références et copie modifiable du catalogue JSON. Les références génériques ne garantissent pas la compatibilité."
        }
        103 => {
            "Enregistrer le catalogue modifié. Conservez les identifiants. Passez archived à true pour retirer une référence des choix."
        }
        104 => "Sites, techniciens et groupes rencontrés sur ce relevé.",
        105 => {
            "Jusqu’à six kits issus des préparations visibles. Ouvrir une fiche pour consulter les suggestions."
        }
        106 => {
            "Saisir de 1 à 200 numéros de tickets préparés, séparés par des virgules. La dernière sélection affichée sert à l’export."
        }
        107 => {
            "Laissez vide pour choisir le fichier HTML ou donnez un nouveau chemin local. Le fichier contient les titres et les notes en clair."
        }
        _ => {
            "Confirmer que vous avez demandé l’impression du dernier aperçu. Cette commande note la demande sans lancer l’imprimante."
        }
    }
}
#[derive(Default)]
pub struct Editor {
    comparison: Option<Comparison>,
    draft: Option<(Instant, u64, Plan)>,
    pub preview: Option<Sheet>,
}
pub struct Sheet {
    revision: u64,
    pub html: String,
    digest: String,
    created: Instant,
}
#[derive(Default)]
struct Total {
    planned: u64,
    prepared: u64,
    reusable: u64,
}
fn totals<'a>(plans: impl IntoIterator<Item = &'a Plan>) -> BTreeMap<(&'a str, &'a str), Total> {
    let mut result = BTreeMap::new();
    let mut used = BTreeSet::new();
    for p in plans {
        if !used.insert(&p.key) {
            continue;
        }
        for v in &p.lines {
            let entry = result
                .entry((v.reference.as_str(), v.unit.as_str()))
                .or_insert_with(Total::default);
            entry.planned += v.planned;
            entry.prepared += v.prepared;
            if v.reusable {
                entry.reusable += v.planned
            }
        }
    }
    result
}
fn html(report: &str) -> String {
    let safe = report
        .replace('&', "&amp;")
        .replace('<', "&lt;")
        .replace('>', "&gt;");
    format!(
        r#"<!doctype html><html lang="fr"><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'"><title>Préparation des interventions</title><style>body{{margin:2cm;color:#13293d;font:16px system-ui}}pre{{font:inherit;white-space:pre-wrap;overflow-wrap:anywhere;line-height:1.55}}</style></head><body><h1>Préparation des interventions</h1><pre>{safe}</pre></body></html>"#
    )
}
pub struct Response {
    pub text: String,
    pub form: Option<String>,
    pub change: Option<Book>,
    pub prompt: Option<String>,
}
impl Response {
    fn new() -> Self {
        Self {
            text: String::new(),
            form: None,
            change: None,
            prompt: None,
        }
    }
}
fn ticket(site: &Site, run: &Run, n: u64) -> Result<Plan> {
    let index = run
        .entries()
        .binary_search_by_key(&n, |v| v.id)
        .map_err(|_| STALE)?;
    let e = &run.entries()[index];
    let [tech, group] = run.owners().get(index).cloned().unwrap_or_default();
    let p = Plan {
        number: e.id,
        key: crate::team::ticket_key(site, n)?,
        title: e.title.clone(),
        place: run
            .locations()
            .ok()
            .and_then(|v| v.get(index))
            .cloned()
            .unwrap_or_default(),
        tech,
        group,
        lines: Vec::new(),
        note: String::new(),
        none: false,
        revision: 0,
    };
    p.validate()?;
    Ok(p)
}
fn selected(input: &str) -> Result<BTreeSet<u64>> {
    if input.is_empty() {
        return Ok(BTreeSet::new());
    }
    let mut set = BTreeSet::new();
    for item in input.split(',') {
        let id = glpi_pilot::connector::read_id(item.trim()).map_err(|_| BAD)?;
        set.insert(id);
        if set.len() > 200 {
            return Err(BAD);
        }
    }
    Ok(set)
}
impl Book {
    fn report(&self, plans: &[&Plan]) -> Result<String> {
        if plans.is_empty() || plans.len() > 200 {
            return Err("Choisissez entre 1 et 200 fiches visibles.");
        }
        let mut out = format!(
            "{} préparation(s) • besoins prévus, aucun mouvement de stock",
            plans.len()
        );
        let mut units = BTreeSet::new();
        for ((id, unit), total) in totals(plans.iter().copied()) {
            if !units.insert(id) {
                out.push_str("\r\nAttention • plusieurs unités pour cette référence.")
            }
            write!(
                out,
                "\r\n{id} • {unit} • prévu {} • prêt {} • reste {} • réutilisable {}",
                amount(total.planned),
                amount(total.prepared),
                amount(total.planned - total.prepared),
                amount(total.reusable)
            )
            .unwrap()
        }
        for p in plans {
            if out.len() > 1_000_000 {
                return Err("Aperçu trop long. Réduisez la sélection.");
            }
            write!(out, "\r\n\r\n{}", p.show()).unwrap();
        }
        Ok(out)
    }
}

pub const CONFLICTS: &[&str] = &[
    "Matériel • comparer les versions",
    "Matériel • conserver la version enregistrée…",
    "Matériel • conserver mon brouillon…",
];
struct Comparison {
    at: Instant,
    scope: String,
    revision: u64,
    current: Plan,
    incoming: Plan,
}
fn same_ticket(p: &Plan, s: &Plan) -> bool {
    p.key == s.key
        && p.number == s.number
        && p.title == s.title
        && p.place == s.place
        && p.tech == s.tech
        && p.group == s.group
}
impl Editor {
    fn conflict(&mut self, book: &Book, fresh: &Plan, op: usize) -> Result<Response> {
        let (at, revision, mine) = self.draft.as_ref().ok_or(CLOSED)?;
        let current = book
            .plans
            .get(&mine.id())
            .ok_or("Aucune version enregistrée à comparer.")?;
        if at.elapsed() >= Duration::from_secs(1800)
            || *revision >= book.revision
            || !same_ticket(mine, fresh)
            || !same_ticket(current, fresh)
        {
            return Err(STALE);
        }
        current.validate()?;
        mine.validate()?;
        let mut result = Response::new();
        if op == 128 {
            self.comparison = None;
            result.text = format!(
                "Version enregistrée • révision {}\r\n{}\r\n\r\nBrouillon de ce poste • ouvert à la révision {}\r\n{}\r\n\r\nChoisissez la version à conserver. Rien n’a été remplacé.",
                book.revision,
                current.show(),
                revision,
                mine.show()
            );
            self.comparison = Some(Comparison {
                at: Instant::now(),
                scope: book.scope.clone(),
                revision: book.revision,
                current: current.clone(),
                incoming: mine.clone(),
            });
            return Ok(result);
        }
        let review = self
            .comparison
            .take()
            .ok_or("Comparez les deux versions avant de choisir.")?;
        if review.scope != book.scope
            || review.revision != book.revision
            || review.current != *current
            || review.incoming != *mine
            || review.at.elapsed() >= Duration::from_secs(1800)
        {
            return Err(STALE);
        }
        let (mut chosen, name) = match op {
            129 => (current.clone(), "la version enregistrée"),
            130 => (mine.clone(), "mon brouillon"),
            _ => return Err(BAD),
        };
        chosen.revision = book.revision.checked_add(1).ok_or(BAD)?;
        let mut next = book.clone();
        next.revision = chosen.revision;
        next.plans.insert(chosen.id(), chosen.clone());
        next.brief = None;
        next.validate(&book.scope)?;
        result.prompt = Some(format!(
            "Conserver {name} pour le ticket #{} ? Ce choix remplacera l’autre version sur ce poste.\n\n{}",
            chosen.number,
            chosen.show()
        ));
        result.text = format!(
            "Choix enregistré • révision {}\r\n{}",
            chosen.revision,
            chosen.show()
        );
        result.change = Some(next);
        Ok(result)
    }
}
impl Editor {
    pub fn dirty(&self) -> bool {
        self.draft.is_some()
    }
    fn active(&self, rev: u64) -> Result<&Plan> {
        let (at, r, p) = self.draft.as_ref().ok_or(CLOSED)?;
        if *r != rev || at.elapsed() >= Duration::from_secs(1800) {
            return Err(STALE);
        }
        Ok(p)
    }
    pub fn sheet(&self, book: &Book) -> Result<&Sheet> {
        self.preview
            .as_ref()
            .filter(|s| {
                s.revision == book.revision && s.created.elapsed() < Duration::from_secs(1800)
            })
            .ok_or("Affichez un nouvel aperçu avant d’exporter ou de noter une impression.")
    }
    pub fn command(
        &mut self,
        site: &Site,
        run: &Run,
        book: &Book,
        op: usize,
        raw: &str,
    ) -> Result<Response> {
        if (128..=130).contains(&op) {
            let id = self.draft.as_ref().ok_or(CLOSED)?.2.number;
            return self.conflict(book, &ticket(site, run, id)?, op);
        }
        if matches!(op, 96..=101) {
            self.comparison = None
        }
        let mut action = Response::new();
        let mut next = None;
        let visible = |p: &&Plan| {
            run.entries()
                .binary_search_by_key(&p.number, |v| v.id)
                .is_ok()
        };
        match op {
            95 | 106 => {
                let ids = selected(raw)?;
                let mut plans = book
                    .plans
                    .values()
                    .filter(visible)
                    .filter(|p| ids.is_empty() || ids.contains(&p.number))
                    .collect::<Vec<_>>();
                plans.sort_by_key(|v| v.number);
                if !ids.is_empty() && ids.len() != plans.len() {
                    return Err(STALE);
                }
                if op == 95 {
                    action.text = format!(
                        "{} fiche(s) du relevé • révision {}",
                        plans.len(),
                        book.revision
                    );
                    for p in plans.into_iter().take(200) {
                        write!(
                            action.text,
                            "\r\n#{} • {} • {}",
                            p.number,
                            p.title,
                            p.state().1
                        )
                        .unwrap()
                    }
                } else {
                    if ids.is_empty() {
                        return Err(help(op));
                    }
                    let report = book.report(&plans)?;
                    let digest = crate::document::hash(&report);
                    let status = book.brief.as_ref().map_or(
                        "Aucune impression relevée".to_owned(),
                        |(prior, date)| {
                            format!(
                                "Dernière demande • {date} • {}",
                                if prior == &digest {
                                    "identique"
                                } else {
                                    "sélection ou contenu modifié"
                                }
                            )
                        },
                    );
                    action.text = format!("{status}\r\n{report}");
                    self.preview = Some(Sheet {
                        revision: book.revision,
                        html: html(&report),
                        digest,
                        created: Instant::now(),
                    });
                }
            }
            96 => {
                if self.dirty() {
                    return Err("Enregistrez ou fermez d’abord la préparation ouverte.");
                }
                let mut plan = ticket(
                    site,
                    run,
                    glpi_pilot::connector::read_id(raw).map_err(|_| BAD)?,
                )?;
                if let Some(old) = book.plans.get(&plan.id()) {
                    plan.note.clone_from(&old.note);
                    plan.lines.clone_from(&old.lines);
                    plan.none = old.none
                }
                action.text = plan.show();
                self.draft = Some((Instant::now(), book.revision, plan))
            }
            97..=99 => {
                let mut plan = self.active(book.revision)?.clone();
                plan.edit(&book.catalogue, op, raw)?;
                action.text = plan.show();
                self.draft.as_mut().ok_or(CLOSED)?.2 = plan;
            }
            100 => {
                let mut p = self.active(book.revision)?.clone();
                let fresh = ticket(site, run, p.number)?;
                if p.key != fresh.key
                    || p.title != fresh.title
                    || p.place != fresh.place
                    || p.group != fresh.group
                    || p.tech != fresh.tech
                {
                    return Err(STALE);
                }
                p.validate()?;
                p.revision = book.revision.checked_add(1).ok_or(BAD)?;
                action.text = p.show();
                action.prompt = Some(format!(
                    "Enregistrer la préparation du ticket #{} sur ce poste ?\n{} • {} ligne(s)",
                    p.number,
                    p.state().1,
                    p.lines.len()
                ));
                let mut change = book.clone();
                change.plans.insert(p.id(), p);
                next = Some(change);
            }
            101 => {
                self.draft = None;
                action.text = CLOSED.into()
            }
            102 => {
                let form = serde_json::to_string(&book.catalogue).map_err(|_| BAD)?;
                action.form = Some(format!("{};{}", book.revision, form));
                action.text = book.catalogue.list();
            }
            103 => {
                if self.dirty() {
                    return Err("Fermez la préparation avant de modifier le catalogue.");
                }
                let (rev, form) = raw.split_once(';').ok_or(BAD)?;
                if rev.parse() != Ok(book.revision) {
                    return Err(STALE);
                }
                let cat = serde_json::from_str::<Catalogue>(form).map_err(|_| BAD)?;
                cat.replaces(&book.catalogue)?;
                action.text = cat.list();
                action.prompt = Some(format!(
                    "Enregistrer le catalogue local de {} références ? Les libellés déjà enregistrés restent inchangés.",
                    cat.references.len()
                ));
                let mut change = book.clone();
                change.catalogue = cat;
                next = Some(change)
            }
            104 => {
                let mut sites = BTreeSet::new();
                if let Ok(places) = run.locations() {
                    sites.extend(places.iter().filter(|s| !s.is_empty()))
                }
                let mut owners = BTreeSet::new();
                let mut groups = BTreeSet::new();
                for [a, b] in run.owners() {
                    if !a.is_empty() {
                        owners.insert(a);
                    }
                    if !b.is_empty() {
                        groups.insert(b);
                    }
                }
                for (title, set) in [
                    ("Sites", sites),
                    ("Techniciens", owners),
                    ("Groupes", groups),
                ] {
                    write!(action.text, "\r\n{title} • {}", set.len()).unwrap();
                    for s in set.into_iter().take(200) {
                        write!(action.text, "\r\n{s}").unwrap()
                    }
                }
            }
            105 => action.text = book.kits(self.active(book.revision)?, run),
            108 => {
                let digest = self.sheet(book)?.digest.clone();
                let mut change = book.clone();
                change.brief = Some((digest, team::stamp()));
                next = Some(change);
                action.text = "Demande notée sur le poste. Aucun lancement d’imprimante.".into();
                action.prompt = Some(
                    "Confirmer que vous avez demandé l’impression des fiches du dernier aperçu ?"
                        .into(),
                )
            }
            _ => return Err(BAD),
        }
        if let Some(mut pending) = next {
            pending.revision = book.revision.checked_add(1).ok_or(BAD)?;
            pending.validate(&book.scope)?;
            action.change = Some(pending)
        }
        Ok(action)
    }
    pub fn saved(&mut self, op: usize) {
        if matches!(op, 100 | 129 | 130) {
            self.comparison = None;
            self.draft = None
        }
        self.preview = None
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    fn cases() -> Value {
        serde_json::from_str(include_str!("../../../parity/field.json")).unwrap()
    }
    fn make(n: u64) -> Plan {
        let site = Site::parse("https://site.example/glpi/").unwrap();
        Plan {
            number: n,
            key: crate::team::ticket_key(&site, n).unwrap(),
            title: format!("Fiche {n}"),
            place: "".into(),
            tech: "".into(),
            group: "".into(),
            lines: Vec::new(),
            note: "".into(),
            none: false,
            revision: 0,
        }
    }
    #[test]
    fn concurrent_draft_requires_review_same_ticket_fresh_revision_and_explicit_choice() {
        let mut current = make(42);
        current.note = "Enregistrée".into();
        current.revision = 3;
        let mut mine = make(42);
        mine.note = "Brouillon".into();
        let mut book = Book {
            scope: "a".repeat(64),
            catalogue: Catalogue::defaults().unwrap(),
            plans: BTreeMap::from([(current.id(), current.clone())]),
            revision: 3,
            brief: None,
        };
        let mut editor = Editor {
            draft: Some((Instant::now(), 2, mine.clone())),
            ..Default::default()
        };
        assert!(editor.conflict(&book, &current, 130).is_err());
        assert!(editor.conflict(&book, &make(41), 128).is_err());
        let preview = editor.conflict(&book, &current, 128).unwrap();
        assert!(preview.text.contains("Brouillon") && preview.text.contains("Enregistrée"));
        book.revision += 1;
        assert!(editor.conflict(&book, &current, 129).is_err());
        for (op, note) in [(129, "Enregistrée"), (130, "Brouillon")] {
            editor.conflict(&book, &current, 128).unwrap();
            let resolution = editor.conflict(&book, &current, op).unwrap();
            assert!(resolution.prompt.is_some());
            let next = resolution.change.unwrap();
            assert_eq!(next.revision, 5);
            assert_eq!(next.plans[&current.id()].note, note);
            assert_eq!(next.plans[&current.id()].revision, 5);
            assert!(editor.conflict(&book, &current, op).is_err())
        }
        editor.conflict(&book, &current, 128).unwrap();
        editor.comparison.as_mut().unwrap().at -= Duration::from_secs(1801);
        assert!(editor.conflict(&book, &current, 130).is_err());
        editor.saved(130);
        assert!(!editor.dirty())
    }
    #[test]
    fn published_field_catalog_validation_and_quantity_bounds() {
        let f = cases();
        let c = Catalogue::defaults().unwrap();
        assert_eq!(json!(c), f["catalogue"]);
        for (i, expected) in f["edits"].as_array().unwrap().iter().enumerate() {
            let mut changed = c.clone();
            match i {
                0 => {
                    changed.references.remove(0);
                }
                1 => changed.references[0].archived = true,
                2 => changed.categories.push(c.categories[0].clone()),
                3 => changed.references[0].unit = "kg".into(),
                _ => changed.references[0].code = "A1".into(),
            }
            assert_eq!(json!(changed.replaces(&c).is_ok()), *expected);
            if i == 1 {
                assert!(changed.active(&c.references[0].id).is_err())
            }
        }
        for x in f["failures"].as_array().unwrap() {
            let mut p = make(42);
            let name = x["reference"].as_str().unwrap();
            let input = format!("{name};{};{};non", x["quantity"], x["prepared"]);
            assert_eq!(json!(p.edit(&c, 97, &input).is_ok()), x["ok"], "{input}");
        }
        for s in [
            "-3",
            ".",
            "0.0011",
            "1e4",
            "10000.001",
            "1,002.1",
            "NaN",
            "",
        ] {
            assert!(quantity(s).is_err())
        }
        assert_eq!(quantity("2,125"), Ok(2125));
    }
    #[test]
    fn published_field_ids_readiness_distinct_totals_and_html() {
        let f = cases();
        let c = Catalogue::defaults().unwrap();
        let mut plans = Vec::new();
        for row in f["checks"].as_array().unwrap() {
            let n = row["number"].as_u64().unwrap();
            let mut p = make(n);
            assert_eq!(p.key, row["key"]);
            assert_eq!(p.id(), row["id"]);
            let raw = match n {
                1 => "",
                2 => "aucun",
                3 => "keyboard-usb;3;1;non",
                4 => "keyboard-usb;2;2;oui",
                5 => "cable-roll;2,125;1,02;non",
                6 => "cable-roll;0.125;0;non",
                7 => "labels;3;0;non",
                8 => continue,
                _ => unreachable!(),
            };
            if n > 1 {
                p.edit(&c, if n == 2 { 99 } else { 97 }, raw).unwrap()
            }
            assert_eq!(p.state().0, row["state"]);
            assert_eq!(p.state().1, row["label"]);
            plans.push(p)
        }
        assert_eq!(plans.len(), f["planCount"].as_u64().unwrap() as usize);
        assert_eq!(
            json!(plans.iter().filter(|p| p.state().0 == "ready").count()),
            f["readyCount"]
        );
        let t = totals(plans.iter().chain(&plans));
        assert_eq!(t.len(), 3);
        for ((key, _), v) in t {
            let row = f["amounts"]
                .as_array()
                .unwrap()
                .iter()
                .find(|r| r["referenceId"] == key)
                .unwrap();
            for (name, n) in [
                ("quantity", v.planned),
                ("preparedQuantity", v.prepared),
                ("remainingQuantity", v.planned - v.prepared),
                ("loadQuantity", v.planned),
                ("reusableQuantity", v.reusable),
            ] {
                assert_eq!(quantity(&row[name].to_string()), Ok(n))
            }
        }
        let output = html("test <script> & </pre>");
        assert!(
            output.contains("&lt;script&gt; &amp; &lt;/pre&gt;") && !output.contains("<script>")
        );
    }
    #[test]
    fn field_stale_save_disabled_profile_and_immutable_labels() {
        let path = std::env::temp_dir().join(format!("glpi-materiel-{}", team::guid().unwrap()));
        {
            let store = Store::open(&path, "https://site.example/glpi/", Role::Tech).unwrap();
            let scope = "a".repeat(64);
            assert!(store.field(Role::User, &scope).is_err());
            let book = store.field(Role::Tech, &scope).unwrap();
            let mut p = make(42);
            p.edit(&book.catalogue, 97, "keyboard-usb;1;0;oui").unwrap();
            let mut updated = book.clone();
            updated.revision = 1;
            updated.plans.insert(p.id(), p.clone());
            assert!(
                store
                    .save_field(Role::Tech, &book, &updated, || false)
                    .is_err()
            );
            store
                .save_field(Role::Tech, &book, &updated, || true)
                .unwrap();
            assert!(
                store
                    .save_field(Role::Tech, &book, &updated, || true)
                    .is_err()
            );
            let mut after = store.field(Role::Tech, &scope).unwrap();
            let r = after
                .catalogue
                .references
                .iter_mut()
                .find(|r| r.id == "keyboard-usb")
                .unwrap();
            r.archived = true;
            r.label = "Autre".into();
            assert!(
                p.edit(&after.catalogue, 97, "keyboard-usb;1;0;oui")
                    .is_err()
            );
            p.edit(&after.catalogue, 98, "1;2;2;non").unwrap();
            assert_eq!(p.lines[0].label, "Clavier USB");
            assert!(p.edit(&after.catalogue, 99, "aucun").is_err());
            p.edit(&after.catalogue, 98, "1;retirer").unwrap();
            p.edit(&after.catalogue, 99, "aucun").unwrap();
            assert!(p.none);
            assert!(
                store
                    .field(Role::Tech, &"f".repeat(64))
                    .unwrap()
                    .plans
                    .is_empty()
            )
        }
        std::fs::remove_dir_all(path).unwrap()
    }
}
