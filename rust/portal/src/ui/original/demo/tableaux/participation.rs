//! Participation on the active rows of one calculated dashboard scope.
//! Counts, visible rows and the clipboard are projections of the same evidence.
use super::*;
use glpi_pilot::context::technician_display as collapse;
use std::cmp::Reverse;

#[cfg(test)]
mod session;

const WIDGET: &str = "Widget introuvable.";
const UNAVAILABLE: &str = "Vérifiez le statut et les colonnes des rédacteurs de suivis, de tâches ou des techniciens attribués.";
const ROSTER: &str = "Une liste de participants accepte au maximum 200 personnes.";
const ENTRY: &str =
    "Chaque participant demande un nom ou un identifiant, et au maximum 16 alias explicites.";
const IDENTITY: &str =
    "Un identifiant GLPI doit être numérique ; une identité par nom doit contenir le nom.";
const EXPLANATION: &str = concat!(
    "Statuts actifs reconnus uniquement. Chaque personne compte une fois par ligne de ticket dans chaque mesure. ",
    "Rédacteur = union des suivis et des tâches ; les deux = intersection. L’attribution vient du champ Technicien et peut recouper la rédaction. ",
    "Les volumes entre personnes et entre mesures ne sont pas additifs. Ils ne comptent ni les interventions, ni le temps passé, ni la productivité. ",
    "L’identité utilise le suffixe numérique entre parenthèses lorsqu’il existe ; sinon le nom exact, avec casse et espaces normalisés."
);
const GROUPS: &str = concat!(
    " La liste configurée regroupe les alias explicites ; chaque ligne compte une fois par regroupement. ",
    "Pour un regroupement, Les deux signifie qu’un rédacteur de suivi et un rédacteur de tâche y figurent, éventuellement deux personnes différentes."
);
const MISSING: &str = " Non renseigné indique l’absence de tout rédacteur ou de tout technicien dans les colonnes disponibles.";

pub(super) fn board_for(s: &Value, b: &Value) -> Local<Value> {
    let source = if b["id"] == "business-participants" {
        "authors"
    } else {
        "comparison"
    };
    let mut copy = b.clone();
    let widgets = copy["widgets"].as_array_mut().ok_or(INVALID)?;
    let mut remaining = 12;
    for board in list(&s["dashboard"]["layout"]["boards"])? {
        for w in list(&board["widgets"])?
            .iter()
            .filter(|w| w["kind"] == "participation" && w["sourceKey"] == source)
        {
            if remaining == 0 {
                break;
            }
            remaining -= 1;
            let mut filters = list(&board["filters"])?.to_vec();
            filters.extend_from_slice(list(&w["filters"])?);
            if filters.len() > 12 {
                continue;
            }
            let input = format!("{}{}", key(&board["id"])?, key(&w["id"])?);
            let digest = format!("{:x}", Sha256::digest(input.as_bytes()));
            let mut item = w.clone();
            item["id"] = json!(format!("business-configured-widget-{}", &digest[..20]));
            item["section"] = json!("people");
            if item["title"].as_str().unwrap_or_default().is_empty() {
                item["title"] = board["name"].clone()
            }
            item["filters"] = Value::Array(filters);
            // The final note remains after the configured cards in both templates.
            widgets.insert(widgets.len().saturating_sub(1), item);
        }
    }
    Ok(copy)
}

pub(super) fn reason(w: &Value, v: &Value) -> &'static str {
    if w["kind"] == "participation"
        && (v["statusAvailable"] != true
            || if w["sourceKey"] == "authors" {
                v["followupsAvailable"] != true && v["tasksAvailable"] != true
            } else {
                v["available"] != true
            })
    {
        UNAVAILABLE
    } else {
        ""
    }
}

fn digits(s: &str) -> bool {
    !s.is_empty() && s.bytes().all(|b| b.is_ascii_digit())
}

fn numbered(name: &str) -> Option<(&str, &str)> {
    let (base, id) = name.strip_suffix(')')?.rsplit_once('(')?;
    digits(id).then_some((base.trim_end(), id))
}
fn actor_id(name: &str) -> String {
    match numbered(name) {
        Some((_, id)) => format!("ID:{id}"),
        None => format!("NOM:{}", upper(name)),
    }
}

// Invariant simple uppercase never expands a character into multiple letters.
pub(super) fn upper(s: &str) -> String {
    s.chars()
        .map(|c| {
            let mut it = c.to_uppercase();
            let first = it.next().unwrap_or(c);
            if c == 'ı' || it.next().is_some() {
                c
            } else {
                first
            }
        })
        .collect()
}
fn name_key(s: &str) -> String {
    upper(numbered(s).map_or(s, |(base, _)| base))
}
fn field<'a>(entry: &'a Value, name: &str, limit: usize) -> Local<&'a str> {
    match entry.get(name) {
        None => Ok(""),
        Some(v) => v
            .as_str()
            .filter(|s| s.encode_utf16().count() <= limit)
            .ok_or(ENTRY),
    }
}
pub(super) fn validate_widget(w: &Value) -> Local<()> {
    let roster = list(&w["participationRoster"]).map_err(|_| ROSTER)?;
    if roster.len() > 200 {
        return Err(ROSTER);
    }
    for entry in roster {
        let identity = field(entry, "identity", 200)?.trim();
        let name = field(entry, "name", 160)?.trim();
        if (identity.is_empty() && name.is_empty())
            || entry.get("aliases").is_some_and(|v| {
                !v.as_array().is_some_and(|a| {
                    a.len() <= 16
                        && a.iter().all(|e| {
                            e.as_str().is_some_and(|s| {
                                !s.trim().is_empty() && s.encode_utf16().count() <= 200
                            })
                        })
                })
            })
        {
            return Err(ENTRY);
        }
        let id = upper(identity);
        if id.strip_prefix("ID:").is_some_and(|s| !digits(s))
            || id.strip_prefix("NOM:").is_some_and(|s| s.trim().is_empty())
        {
            return Err(IDENTITY);
        }
    }
    Ok(())
}

fn roster_id(s: &str) -> String {
    let normalized = upper(&collapse(s));
    if normalized.is_empty() || normalized.starts_with("ID:") {
        return normalized;
    }
    if let Some(name) = normalized.strip_prefix("NOM:") {
        return format!("NOM:{}", name.trim());
    }
    if digits(&normalized) {
        return format!("ID:{normalized}");
    }
    actor_id(&normalized)
}
pub(in crate::ui::original::demo) fn clip(s: &str, limit: usize) -> String {
    let mut used = 0;
    for (i, c) in s.char_indices() {
        used += c.len_utf16();
        if used > limit {
            return format!("{}…", &s[..i]);
        }
    }
    s.to_owned()
}

// A row may contribute to several roles for the same person. Merging evidence
// first makes a team's intersection include co-authors of the same ticket.
const FOLLOWUP: u8 = 1;
const TASK: u8 = 2;
const ASSIGNED: u8 = 4;
const WRITERS: u8 = FOLLOWUP | TASK;
const MEASURES: [&str; 5] = ["followups", "tasks", "both", "writers", "assigned"];
fn matches_role(bits: u8, measure: usize) -> bool {
    match measure {
        0 => bits & FOLLOWUP != 0,
        1 => bits & TASK != 0,
        2 => bits & WRITERS == WRITERS,
        3 => bits & WRITERS != 0,
        _ => bits & ASSIGNED != 0,
    }
}

#[derive(Default)]
struct Person {
    identity: String,
    name: String,
    observed: Vec<String>,
    seen: BTreeSet<String>,
    rows: BTreeMap<usize, u8>,
}
impl Person {
    fn new(identity: String, name: String) -> Self {
        Self {
            identity,
            name,
            ..Self::default()
        }
    }
    fn observe(&mut self, name: String) {
        if self.seen.insert(upper(&name)) {
            self.observed.push(name)
        }
    }
    fn absorb(&mut self, actor: Self) {
        for name in actor.observed {
            self.observe(name)
        }
        for (i, roles) in actor.rows {
            *self.rows.entry(i).or_default() |= roles
        }
    }
    fn key(&self) -> String {
        format!("participant:{:X}", Sha256::digest(self.identity.as_bytes()))
    }
    fn counts(&self, flags: &Flags) -> [Option<usize>; 5] {
        let mut counts = [0usize; 5];
        for &bits in self.rows.values() {
            for (m, n) in counts.iter_mut().enumerate() {
                *n += usize::from(matches_role(bits, m))
            }
        }
        std::array::from_fn(|m| flags.has(&self.identity, m).then_some(counts[m]))
    }
    fn response(&self, counts: [Option<usize>; 5]) -> Value {
        let [followups, tasks, both, writers, assigned] = counts;
        let observed = self
            .observed
            .iter()
            .take(16)
            .map(|name| clip(name, 300))
            .collect::<Vec<_>>();
        json!({"key":self.key(),"identity":clip(&self.identity,200),"name":clip(&self.name,300),
            "isAggregate":!self.identity.starts_with("ID:")&&!self.identity.starts_with("NOM:"),
            "followups":followups,"tasks":tasks,"both":both,"writers":writers,"assigned":assigned,"observedNames":observed})
    }
}

struct Flags {
    status: bool,
    followups: bool,
    tasks: bool,
    assignment: bool,
}
impl Flags {
    fn has(&self, identity: &str, m: usize) -> bool {
        self.status
            && !(identity == "unspecified" && m < 3)
            && match m {
                0 => self.followups,
                1 => self.tasks,
                2 | 3 => self.tasks && self.followups,
                _ => self.assignment,
            }
    }
}
struct Participation {
    flags: Flags,
    people: Vec<Person>,
    population: usize,
    grain: &'static str,
    warnings: Vec<String>,
    configured: bool,
}

fn regroup(roster: &[Value], actors: Vec<Person>, warnings: &mut Vec<String>) -> Vec<Person> {
    let mut identities = Vec::new();
    let mut exact = BTreeMap::<String, BTreeSet<usize>>::new();
    let mut names = BTreeMap::<String, BTreeSet<usize>>::new();
    let mut buckets = Vec::new();
    for (i, e) in roster.iter().enumerate() {
        let id = roster_id(e["identity"].as_str().unwrap_or_default());
        let name = collapse(e["name"].as_str().unwrap_or_default());
        if !id.is_empty() {
            exact.entry(id.clone()).or_default().insert(i);
        }
        let aliases = e["aliases"]
            .as_array()
            .into_iter()
            .flatten()
            .filter_map(Value::as_str);
        for raw in aliases
            .chain([name.as_str()])
            .chain(id.strip_prefix("NOM:"))
        {
            let k = name_key(&collapse(raw));
            if !k.is_empty() {
                names.entry(k).or_default().insert(i);
            }
        }
        let display = if name.is_empty() { id.clone() } else { name };
        buckets.push(Person::new(format!("roster:{i}"), display));
        identities.push(id);
    }
    let mut numbered_names = BTreeMap::<String, BTreeSet<String>>::new();
    for actor in actors.iter().filter(|a| a.identity.starts_with("ID:")) {
        for observed in &actor.observed {
            let k = name_key(observed);
            if names.contains_key(&k) {
                numbered_names
                    .entry(k)
                    .or_default()
                    .insert(actor.identity.clone());
            }
        }
    }

    let mut other = Person::new("other".into(), "Autres".into());
    let mut ambiguous = 0usize;
    for actor in actors {
        let mut candidates = BTreeSet::<usize>::new();
        let mut conflict = false;
        if let Some(matches) = exact.get(&actor.identity) {
            candidates.extend(matches);
        } else {
            for observed in &actor.observed {
                let k = name_key(observed);
                let Some(possible) = names.get(&k) else {
                    continue;
                };
                let known = numbered_names.get(&k);
                if known.is_some_and(|ids| ids.len() > 1) {
                    conflict = true;
                    continue;
                }
                for &i in possible {
                    let id = &identities[i];
                    if id.starts_with("ID:")
                        && (actor.identity.starts_with("ID:") && actor.identity != *id
                            || actor.identity.starts_with("NOM:")
                                && known.is_some_and(|ids| !ids.contains(id)))
                    {
                        continue;
                    }
                    candidates.insert(i);
                }
            }
        }
        if candidates.len() == 1
            && let Some(&i) = candidates.first()
        {
            buckets[i].absorb(actor)
        } else {
            ambiguous += usize::from(conflict || candidates.len() > 1);
            other.absorb(actor)
        }
    }
    if ambiguous > 0 {
        let mut n = ambiguous.to_string();
        for pos in (1..n.len()).rev().skip(2).step_by(3) {
            n.insert(pos, '\u{202f}')
        }
        warnings.push(format!("{n} identités ne peuvent pas être rattachées sans ambiguïté à la liste configurée ; elles restent dans Autres, sans choix automatique."));
    }
    buckets.push(other);
    buckets
}

// The unassigned metric checks the complete group cell. In contrast,
// without-group and active-multiple-groups examine the parsed member list.
pub(in crate::ui::original) fn is_missing(raw: &str) -> bool {
    matches!(
        glpi_pilot::copies::lists::mapping::norm(raw).as_str(),
        "" | "aucun"
            | "aucune"
            | "none"
            | "null"
            | "non renseigne"
            | "non renseignee"
            | "non attribue"
            | "non attribuee"
            | "non affecte"
            | "non affectee"
            | "n a"
            | "n d"
            | "0"
    )
}

pub(in crate::ui::original) fn members(d: &Source<'_>, row: usize, k: usize) -> Vec<String> {
    let role = match k {
        7 => "assignee",
        9 => "followupAuthor",
        10 => "taskAuthor",
        14 => "group",
        _ => return Vec::new(),
    };
    let Some(col) = d.mapped[k] else {
        return Vec::new();
    };
    let raw = d.table.rows()[row][col].trim();
    if raw.is_empty() {
        return Vec::new();
    }
    match d.mapping {
        Some(m) => m.names(role, raw),
        None => crate::harvest::dispatch::labels(raw),
    }
}

fn observe(
    d: &Source<'_>,
    row: usize,
    actors: &mut BTreeMap<String, Person>,
    missing: &mut Person,
) {
    let mut present = 0;
    for (k, flag) in [(9, FOLLOWUP), (10, TASK), (7, ASSIGNED)] {
        for raw_name in members(d, row, k) {
            let name = collapse(&raw_name);
            let id = actor_id(&name);
            let person = actors
                .entry(id)
                .or_insert_with_key(|id| Person::new(id.clone(), name.clone()));
            person.observe(name);
            *person.rows.entry(row).or_default() |= flag;
            present |= flag;
        }
    }
    let mut absent = 0;
    if present & WRITERS == 0 {
        absent |= WRITERS
    }
    if present & ASSIGNED == 0 {
        absent |= ASSIGNED
    }
    if absent != 0 {
        missing.rows.insert(row, absent);
    }
}

fn build(d: &Source<'_>, rows: &[usize], w: &Value) -> Local<Participation> {
    validate_widget(w)?;
    let roster = list(&w["participationRoster"])?;
    let configured = !roster.is_empty();
    let mut actors = BTreeMap::new();
    let mut missing = Person::new("unspecified".into(), "Non renseigné".into());
    let mut ids = BTreeSet::new();
    let mut tickets = d.mapped[0].is_some();
    let mut unknown = 0;
    let mut population = 0;
    for &i in rows {
        if i >= d.table.rows().len() {
            return Err("Ligne devenue indisponible.");
        }
        if tickets && !d.reliable {
            let raw = d.cell(i, 0).trim();
            tickets = !raw.contains('\u{2007}')
                && glpi_pilot::ticket::normalize_id(raw).is_some_and(|id| ids.insert(id));
        }
        match crate::signals::status(d.cell(i, 2)) {
            0 => unknown += 1,
            1..=4 => {
                population += 1;
                observe(d, i, &mut actors, &mut missing)
            }
            _ => {}
        }
    }
    let flags = Flags {
        status: d.mapped[2].is_some() && (rows.is_empty() || unknown < rows.len()),
        followups: d.mapped[9].is_some(),
        tasks: d.mapped[10].is_some(),
        assignment: d.mapped[7].is_some(),
    };
    let mut warnings = Vec::new();
    for (warn, message) in [
        (
            !flags.status,
            "Les statuts actifs ne peuvent pas être établis ; la participation est indisponible.",
        ),
        (
            !flags.followups,
            "La colonne des rédacteurs de suivis est absente ou ambiguë ; l’union des rédacteurs reste indisponible.",
        ),
        (
            !flags.tasks,
            "La colonne des rédacteurs de tâches est absente ou ambiguë ; l’union des rédacteurs reste indisponible.",
        ),
        (
            !flags.assignment,
            "La colonne des techniciens attribués est absente ou ambiguë ; les attributions restent indisponibles.",
        ),
        (
            d.mapped[2].is_some() && unknown > 0,
            "Les lignes de statut absent ou inconnu sont exclues des actifs ; aucune activité n’est supposée pour ces lignes.",
        ),
        (
            !tickets,
            "Les identifiants ne permettent pas de garantir des tickets uniques : les valeurs comptent des occurrences de lignes, sans dédoublonnage implicite.",
        ),
        (
            !d.complete,
            "La participation décrit uniquement les lignes disponibles dans ce relevé ; son exhaustivité n’est pas confirmée.",
        ),
    ] {
        if warn {
            warnings.push(message.to_owned())
        }
    }

    // BTreeMap provides the final ordinal identity tie-break before stable sort.
    let mut people = actors.into_values().collect::<Vec<_>>();
    people.sort_by_cached_key(|a| {
        let [f, t, _, writers, assigned] = a.counts(&flags);
        (
            Reverse(writers.or(f).or(t).unwrap_or_default()),
            Reverse(assigned.unwrap_or_default()),
            upper(&a.name),
        )
    });
    if configured {
        people = regroup(roster, people, &mut warnings);
    } else if w["sourceKey"] == "authors" {
        people.retain(|person| person.rows.values().any(|bits| bits & WRITERS != 0));
    }
    people.push(missing);
    Ok(Participation {
        flags,
        people,
        population,
        grain: if tickets { "tickets" } else { "lignes" },
        warnings,
        configured,
    })
}

pub(super) fn content(
    d: &Source<'_>,
    rows: &[usize],
    w: &Value,
    offset: usize,
    limit: usize,
) -> Local<Value> {
    let result = build(d, rows, w)?;
    let f = &result.flags;
    let mut participants = Vec::new();
    let mut maximum = 0;
    for (i, actor) in result.people.iter().enumerate() {
        let counts = actor.counts(f);
        let measures = if w["sourceKey"] == "comparison" {
            &counts[3..]
        } else {
            &counts[..4]
        };
        maximum = maximum.max(measures.iter().flatten().copied().max().unwrap_or_default());
        if i >= offset && participants.len() < limit {
            participants.push(actor.response(counts));
        }
    }
    let groups = if result.configured { GROUPS } else { "" };
    Ok(json!({
        "available":f.status&&(f.followups||f.tasks||f.assignment),"statusAvailable":f.status,
        "followupsAvailable":f.followups,"tasksAvailable":f.tasks,"assignmentAvailable":f.assignment,
        "grain":result.grain,"population":result.population,"total":result.people.len(),"offset":offset,
        "limit":limit,"maximumCount":maximum,"participants":participants,"warnings":result.warnings,
        "explanation":format!("{EXPLANATION}{groups}{MISSING}")
    }))
}

pub(super) fn argument<'a>(
    a: &'a Value,
    name: &str,
    limit: usize,
    error: &'static str,
) -> Local<&'a str> {
    match &a[name] {
        Value::Null => Ok(""),
        v => v
            .as_str()
            .filter(|s| s.encode_utf16().count() <= limit)
            .ok_or(error),
    }
}
pub(super) fn number(a: &Value, name: &str, default: usize, max: usize) -> Local<usize> {
    let Some(v) = a.get(name) else {
        return Ok(default);
    };
    v.as_u64()
        .and_then(|n| usize::try_from(n).ok())
        .filter(|n| *n <= max && (*n > 0 || name != "limit"))
        .ok_or(match name {
            "offset" => "Valeur numérique hors limites : offset",
            "limit" => "Valeur numérique hors limites : limit",
            _ => "Valeur numérique hors limites : columnOffset",
        })
}

pub(super) fn details(
    d: &Source<'_>,
    run: &Run,
    board: &Value,
    op: &str,
    a: &Value,
) -> Local<Value> {
    let id = argument(a, "widgetId", 96, "Champ texte invalide : widgetId")?;
    let rows = run.scope(a).map_err(|_| WIDGET)?;
    let participant = argument(a, "key", 200, "Champ texte invalide : key")?;
    let widget = || {
        array(&board["widgets"])?
            .iter()
            .find(|w| w["id"] == id)
            .ok_or(WIDGET)
    };
    if op == "dashboard.data" {
        let offset = number(a, "offset", 0, 1_000_000)?;
        let limit = number(a, "limit", 100, 500)?;
        return content(d, rows, widget()?, offset, limit);
    }
    if op == "dashboard.copyIds" {
        if d.mapped[0].is_none() {
            return Err("La colonne des identifiants est absente ou ambiguë.");
        }
    } else {
        argument(a, "label", 1000, "Champ texte invalide : label")?;
    }
    let part = argument(a, "part", 40, "Champ texte invalide : part")?;
    let result = build(d, rows, widget()?)?;
    let actor = result
        .people
        .iter()
        .find(|person| person.key() == participant)
        .ok_or("Participant absent du périmètre.")?;
    let measure = MEASURES
        .iter()
        .position(|&s| s == part)
        .ok_or("Mesure de participation inconnue.")?;
    if !result.flags.has(&actor.identity, measure) {
        return Err("Cette mesure est indisponible ; vérifiez les colonnes source.");
    }
    let selected = actor
        .rows
        .iter()
        .filter_map(|(&i, &bits)| matches_role(bits, measure).then_some(i));
    if op == "dashboard.copyIds" {
        return copy_ids(selected.map(|i| d.cell(i, 0)));
    }
    row_page(d, run, a, selected.collect())
}
pub(super) fn row_page(
    d: &Source<'_>,
    run: &Run,
    a: &Value,
    mut selected: Vec<usize>,
) -> Local<Value> {
    match argument(a, "sortKey", 40, "Champ texte invalide : sortKey")? {
        "" => {}
        "requester-site" => {
            // A plain list has no verified site-by-row geography. As in 6.4
            // the site tie-break is empty for every row of such a source.
            selected.sort_by_cached_key(|&i| {
                let raw = d.mapped[6].map_or("", |c| d.table.rows()[i][c].as_str());
                (
                    upper(raw),
                    d.cell(i, 0).trim().parse::<i64>().unwrap_or(i64::MAX),
                    i,
                )
            })
        }
        _ => return Err("Tri du détail inconnu."),
    }
    number(a, "offset", 0, 1_000_000)?;
    number(a, "limit", 50, 100)?;
    number(a, "columnOffset", 0, 16_384)?;
    indicateurs::page(d.table, &selected, a, run.revision)
}
