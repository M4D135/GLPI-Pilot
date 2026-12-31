//! Timeline and oldest active tickets use the clock of the current calculation.
//! Group membership never changes the source row order used for detail or copy.
use super::indicateurs::STATUS;
use super::participation::{argument, clip, members, number, row_page, upper};
use super::*;
use chrono::{Days, NaiveDate, NaiveDateTime};
use glpi_pilot::{context::technician_display, copies::lists::mapping::norm, ticket::normalize_id};

#[cfg(test)]
mod session;

const UNAVAILABLE: &str = "Le classement des plus anciens est indisponible.";
const BAD_WIDGET: &str = "Widget introuvable.";
const NO_DATES: &str =
    "Aucune date d’ouverture, de résolution ou de clôture exploitable dans ce périmètre.";
const EXPLANATION: &str = concat!(
    "Stock actif reconnu, tous types de tickets, dans le périmètre sélectionné. ",
    "Une ligne multigroupe participe à chaque groupe ; les stocks des groupes ne s’additionnent pas. ",
    "Les identifiants répétés dans le relevé restent des occurrences distinctes ; le contrôle des ID répétés du relevé est indépendant des participations multigroupes. ",
    "Le stock inclut les dates d’ouverture absentes, invalides ou postérieures au jour de référence, présentées séparément et exclues du classement. ",
    "Âge = jour de référence − jour d’ouverture, en jours calendaires ; une ouverture le même jour a un âge de zéro. ",
    "Les ouvertures retenues sont triées par date et heure, puis ID numérique, puis index source pour départager les égalités. ",
    "Les groupes suivent leur ouverture la plus ancienne, puis leur nom ; les groupes sans date valide sont placés à la fin. ",
    "La couleur compare l’âge au maximum commun du périmètre : repère visuel relatif, sans seuil SLA ni interprétation météo. ",
    "Les statuts inconnus sont exclus du stock actif et signalés séparément."
);

const DATES: [usize; 3] = [4, 20, 15]; // created, resolved, closed
fn timestamp(value: NaiveDateTime) -> String {
    let mut stamp = value.format("%Y-%m-%dT%H:%M:%S%.f").to_string();
    if stamp.contains('.') {
        while stamp.ends_with('0') {
            stamp.pop();
        }
    }
    stamp
}

fn timeline(d: &Source<'_>, rows: &[usize]) -> Local<Value> {
    let end = d.opened.date();
    let mut counts = [DATES.map(|k| d.require(k).is_ok().then_some(0usize)); 30];
    for &i in rows {
        if i >= d.table.rows().len() {
            return Err("Ligne devenue indisponible.");
        }
        for (c, &k) in DATES.iter().enumerate() {
            if counts[0][c].is_none() {
                continue;
            }
            // DashboardService excludes future instants here. Oldest compares
            // calendar days instead and therefore includes a later hour today.
            if let Ok(date) = d.date(i, k)
                && date <= d.opened
            {
                let age = (end - date.date()).num_days() as usize;
                if age < 30
                    && let Some(n) = &mut counts[29 - age][c]
                {
                    *n += 1;
                }
            }
        }
    }
    let mut days = Vec::with_capacity(30);
    for (i, [created, resolved, closed]) in counts.into_iter().enumerate() {
        let day = end.checked_sub_days(Days::new(29 - i as u64)).ok_or(BAD)?;
        days.push(json!({"date":format!("{day}T00:00:00"),"created":created,"resolved":resolved,"closed":closed}));
    }
    Ok(Value::Array(days))
}

pub(super) fn reason(d: &Source<'_>, rows: &[usize], w: &Value, v: &Value) -> String {
    if w["kind"] != "timeline" {
        return v["unavailableReason"].as_str().unwrap_or("").into();
    }
    // A mapped, empty scope is valid, as are dates older than the 30-day view.
    let available = DATES.iter().any(|&k| {
        d.require(k).is_ok()
            && (rows.is_empty()
                || rows
                    .iter()
                    .any(|&i| d.date(i, k).is_ok_and(|at| at <= d.opened)))
    });
    if available {
        String::new()
    } else {
        NO_DATES.into()
    }
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum StateOfDate {
    Dated,
    Missing,
    Invalid,
    Future,
    Unavailable,
}

struct Occurrence {
    source: usize,
    state: StateOfDate,
    opened: Option<NaiveDateTime>,
    numeric_id: Option<u64>,
}
impl Occurrence {
    fn age(&self, today: NaiveDate) -> Option<i64> {
        self.opened.map(|date| (today - date.date()).num_days())
    }
    fn ticket(&self, d: &Source<'_>, maximum: i64) -> Value {
        let i = self.source;
        let age = self.age(d.opened.date()).unwrap_or_default();
        let relative = if maximum > 0 {
            age as f64 / maximum as f64
        } else {
            0.0
        };
        let fraction = if relative == 0.0 {
            json!(0)
        } else if relative == 1.0 {
            json!(1)
        } else {
            json!(relative)
        };
        let red = (235.0 + 17.0 * relative).round_ties_even() as u8;
        let green = (245.0 - 66.0 * relative).round_ties_even() as u8;
        let blue = (251.0 - 113.0 * relative).round_ties_even() as u8;
        let status = crate::signals::status(d.cell(i, 2)) as usize;
        json!({"index":i,"id":clip(d.cell(i,0).trim(),200),"title":clip(d.cell(i,1).trim(),1000),
            "status":STATUS[status],"priority":d.cell(i,5).trim(),"assignee":clip(d.cell(i,7).trim(),1000),
            "openedAt":self.opened.map(timestamp),"ageDays":age,"relativeAge":fraction,
            "color":format!("#{red:02X}{green:02X}{blue:02X}")})
    }
}

fn classify(d: &Source<'_>, i: usize) -> (StateOfDate, Option<NaiveDateTime>) {
    if d.mapped[4].is_none() {
        return (StateOfDate::Unavailable, None);
    }
    if matches!(
        norm(d.cell(i, 4)).as_str(),
        "" | "aucun"
            | "aucune"
            | "none"
            | "null"
            | "non renseigne"
            | "non renseignee"
            | "n a"
            | "n d"
            | "0"
    ) {
        return (StateOfDate::Missing, None);
    }
    match d.date(i, 4) {
        Err(_) => (StateOfDate::Invalid, None),
        Ok(t) if t.date() > d.opened.date() => (StateOfDate::Future, None),
        Ok(t) => (StateOfDate::Dated, Some(t)),
    }
}

#[derive(Default)]
struct Counts {
    count: usize,
    dated: usize,
    missing: usize,
    invalid: usize,
    future: usize,
}
impl Counts {
    fn add(&mut self, state: StateOfDate) {
        self.count += 1;
        match state {
            StateOfDate::Dated => self.dated += 1,
            StateOfDate::Missing => self.missing += 1,
            StateOfDate::Invalid => self.invalid += 1,
            StateOfDate::Future => self.future += 1,
            StateOfDate::Unavailable => {}
        }
    }
    fn object(&self) -> Value {
        json!({"count":self.count,"datedCount":self.dated,"missingDateCount":self.missing,
            "invalidDateCount":self.invalid,"futureDateCount":self.future,
            "unrankedCount":self.missing+self.invalid+self.future})
    }
}

#[derive(Default)]
struct Group {
    key: String,
    label: String,
    counts: Counts,
    members: Vec<usize>,
    first: Vec<usize>,
}
impl Group {
    fn new(key: String, label: String) -> Self {
        Self {
            key,
            label,
            ..Self::default()
        }
    }
    fn add(&mut self, occurrences: &[Occurrence], index: usize, top: usize) {
        let occurrence = &occurrences[index];
        self.counts.add(occurrence.state);
        self.members.push(index);
        if occurrence.state != StateOfDate::Dated {
            return;
        }
        let order = |o: &Occurrence| (o.opened, o.numeric_id.is_none(), o.numeric_id, o.source);
        let incoming = order(occurrence);
        let position = self
            .first
            .partition_point(|&i| order(&occurrences[i]) < incoming);
        if position < top {
            self.first.insert(position, index);
            self.first.truncate(top);
        }
    }
    fn response(&self, d: &Source<'_>, all: &[Occurrence], maximum: i64) -> Value {
        let oldest = self
            .first
            .iter()
            .map(|&i| all[i].ticket(d, maximum))
            .collect::<Vec<_>>();
        let mut group = self.counts.object();
        group["key"] = json!(self.key);
        group["label"] = json!(clip(&self.label, 1000));
        group["oldestOpenedAt"] = oldest
            .first()
            .map_or(Value::Null, |o| o["openedAt"].clone());
        group["maximumAgeDays"] = oldest.first().map_or(Value::Null, |o| o["ageDays"].clone());
        group["color"] = match oldest.first() {
            Some(ticket) => ticket["color"].clone(),
            None if self.key == "scope:" => json!("#ebf5fb"),
            None => json!(""),
        };
        group["oldest"] = Value::Array(oldest);
        group
    }
}

struct Ranking {
    records: Vec<Occurrence>,
    counts: Counts,
    groups: Vec<Group>,
    unknown: usize,
    maximum: Option<i64>,
    grain: &'static str,
    reason: &'static str,
    top: usize,
}

fn unavailable(d: &Source<'_>, rows: &[usize], unknown: usize, whole: bool) -> &'static str {
    match (d.mapped[2].is_some(), d.mapped[4].is_some()) {
        (false, false) => "Correspondances nécessaires : Statut, Date d’ouverture.",
        (false, true) => "Correspondances nécessaires : Statut.",
        (true, false) => "Correspondances nécessaires : Date d’ouverture.",
        _ if unknown != 0 && unknown == rows.len() => {
            "Aucun statut reconnu ne permet de déterminer le stock actif."
        }
        _ if !whole && d.mapped[14].is_none() => {
            "Correspondances nécessaires pour le classement par groupe : Groupe attribué."
        }
        _ => "",
    }
}

fn add_groups(
    d: &Source<'_>,
    groups: &mut BTreeMap<String, Group>,
    records: &[Occurrence],
    index: usize,
) {
    let mut keys = BTreeSet::new();
    for raw in members(d, records[index].source, 14) {
        let name = technician_display(&raw);
        let id = format!("group:{}", upper(&name));
        if name.is_empty() || !keys.insert(id.clone()) {
            continue;
        }
        groups
            .entry(id)
            .or_insert_with_key(|identity| {
                let selector = format!("group:{:X}", Sha256::digest(identity.as_bytes()));
                Group::new(selector, name)
            })
            .add(records, index, 5);
    }
    if keys.is_empty() {
        groups
            .entry("unassigned:".to_owned())
            .or_insert_with(|| Group::new("unassigned:".into(), "Sans groupe".into()))
            .add(records, index, 5)
    }
}

impl Ranking {
    fn build(d: &Source<'_>, rows: &[usize], widget: &Value) -> Local<Self> {
        let whole = widget["sourceKey"] == "tickets";
        let title = widget["title"]
            .as_str()
            .filter(|s| !s.trim().is_empty())
            .unwrap_or("Actifs du périmètre");
        let mut scope = Group::new("scope:".into(), title.into());
        let mut groups = BTreeMap::new();
        let mut counts = Counts::default();
        let mut records = Vec::new();
        let mut unknown = 0;
        let mut maximum = None;
        let mut seen = BTreeSet::new();
        let mut ids = BTreeSet::new();
        let mut reliable = d.mapped[0].is_some();
        for &source in rows {
            if source >= d.table.rows().len() || !seen.insert(source) {
                return Err("Le périmètre des plus anciens contient une ligne absente ou répétée.");
            }
            // Source diagnostics include non-active rows; a duplicate outside
            // this filtered scope, however, has no bearing on the current grain.
            let raw = d.cell(source, 0).trim();
            let numeric_id = if raw.contains('\u{2007}') {
                None
            } else {
                normalize_id(raw).and_then(|id| id.parse::<u64>().ok())
            };
            if reliable && !d.reliable {
                reliable = numeric_id.is_some_and(|id| ids.insert(id));
            }
            match crate::signals::status(d.cell(source, 2)) {
                0 => {
                    unknown += usize::from(d.mapped[2].is_some());
                    continue;
                }
                1..=4 => {}
                _ => continue,
            }
            let (state, opened) = classify(d, source);
            let occurrence = Occurrence {
                source,
                state,
                opened,
                numeric_id,
            };
            maximum = maximum.max(occurrence.age(d.opened.date()));
            let index = records.len();
            counts.add(state);
            records.push(occurrence);
            if whole {
                scope.add(&records, index, 10)
            } else if d.mapped[14].is_some() && d.mapped[4].is_some() {
                add_groups(d, &mut groups, &records, index)
            }
        }
        let reason = unavailable(d, rows, unknown, whole);
        let groups = if !reason.is_empty() {
            Vec::new()
        } else if whole {
            vec![scope]
        } else {
            let mut list = groups.into_values().collect::<Vec<_>>();
            list.sort_by_cached_key(|g| {
                let date = g.first.first().and_then(|&i| records[i].opened);
                (date.is_none(), date, upper(&g.label), g.key.clone())
            });
            list
        };
        Ok(Self {
            records,
            counts,
            groups,
            unknown,
            maximum,
            reason,
            grain: if reliable { "tickets" } else { "occurrences" },
            top: if whole { 10 } else { 5 },
        })
    }
    fn response(&self, d: &Source<'_>, offset: usize, limit: usize) -> Value {
        let groups = self
            .groups
            .iter()
            .skip(offset)
            .take(limit)
            .map(|g| g.response(d, &self.records, self.maximum.unwrap_or_default()))
            .collect::<Vec<_>>();
        let mut result = self.counts.object();
        result["available"] = json!(self.reason.is_empty());
        result["unavailableReason"] = json!(self.reason);
        result["referenceDate"] = json!(format!("{}T00:00:00", d.opened.date()));
        result["grain"] = json!(self.grain);
        result["topCount"] = json!(self.top);
        result["unknownStatusCount"] = json!(self.unknown);
        result["maximumAgeDays"] = json!(self.maximum);
        result["explanation"] = json!(EXPLANATION);
        result["total"] = json!(self.groups.len());
        result["offset"] = json!(offset);
        result["limit"] = json!(limit);
        result["groups"] = Value::Array(groups);
        result
    }
    fn select(&self, selector: &str, part: &str) -> Local<Vec<usize>> {
        if !self.reason.is_empty() {
            return Err(UNAVAILABLE);
        }
        let group = self
            .groups
            .iter()
            .find(|g| g.key == selector)
            .ok_or("Groupe absent du classement.")?;
        let expected = match part {
            "stock" => None,
            "dated" => Some(StateOfDate::Dated),
            "missing" => Some(StateOfDate::Missing),
            "invalid" => Some(StateOfDate::Invalid),
            "future" => Some(StateOfDate::Future),
            _ => return Err("Population de dates inconnue."),
        };
        Ok(group
            .members
            .iter()
            .filter_map(|&id| {
                let record = &self.records[id];
                expected
                    .is_none_or(|state| record.state == state)
                    .then_some(record.source)
            })
            .collect())
    }
}

pub(super) fn content(d: &Source<'_>, rows: &[usize], w: &Value, top: usize) -> Local<Value> {
    if w["kind"] == "timeline" {
        timeline(d, rows)
    } else {
        Ok(Ranking::build(d, rows, w)?.response(d, 0, top))
    }
}

pub(super) fn details(
    d: &Source<'_>,
    run: &Run,
    board: &Value,
    op: &str,
    a: &Value,
) -> Local<Value> {
    let id = argument(a, "widgetId", 96, "Champ texte invalide : widgetId")?;
    let rows = run.scope(a).map_err(|_| BAD_WIDGET)?;
    let selector = argument(a, "key", 200, "Champ texte invalide : key")?;
    let widget = || {
        array(&board["widgets"])?
            .iter()
            .find(|w| w["id"] == id)
            .ok_or(BAD_WIDGET)
    };
    if op == "dashboard.data" {
        let offset = number(a, "offset", 0, 1_000_000)?;
        let limit = number(a, "limit", 100, 500)?;
        if a["kind"] != "oldest" {
            return Err("Série détaillée inconnue.");
        }
        return Ok(Ranking::build(d, rows, widget()?)?.response(d, offset, limit));
    }
    if op == "dashboard.copyIds" {
        if d.mapped[0].is_none() {
            return Err("La colonne des identifiants est absente ou ambiguë.");
        }
    } else {
        argument(a, "label", 1000, "Champ texte invalide : label")?;
    }
    if a["kind"] != "oldest" {
        return Err("Type de détail inconnu.");
    }
    let part = if a["part"].is_null() {
        "stock"
    } else {
        argument(a, "part", 40, "Champ texte invalide : part")?
    };
    let selected = Ranking::build(d, rows, widget()?)?.select(selector, part)?;
    if op == "dashboard.copyIds" {
        return copy_ids(selected.iter().map(|&i| d.cell(i, 0)));
    }
    row_page(d, run, a, selected)
}
