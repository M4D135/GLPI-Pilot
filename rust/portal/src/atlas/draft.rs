//! Native editing of the GLPI reference dictionary. The catalog is stored with
//! its map projection in the same encrypted, locked workspace and backup.
mod maps;
use super::{Atlas, Place, Result, csv, plain};
use crate::{
    team,
    workspace::{Store, require},
};
use glpi_pilot::permissions::Role;
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};
use std::path::Path;
const BAD: &str = "Référentiel invalide. Vérifiez le format des champs et les identifiants.";
const PARENT: &str = "Le parent doit désigner une et une seule référence.";
const STALE: &str = "Aperçu périmé ou absent. Reprenez le comparatif sur le brouillon actuel.";
const LIMIT: usize = 8 * 1024 * 1024;
const HEADERS: [&str; 21] = [
    "Type",
    "Id",
    "VilleId",
    "Nom",
    "Alias",
    "CodePostal",
    "Region",
    "Departement",
    "Secteur",
    "Adresse",
    "Latitude",
    "Longitude",
    "Exclusions",
    "Regles",
    "Territoire",
    "SiteId",
    "Etage",
    "Ouvertures",
    "Fermetures",
    "Contact",
    "Materiel",
];
const TYPES: [&str; 3] = ["Ville", "Site", "Bâtiment"];
const PREFIX: [&str; 3] = ["city", "site", "building"];
const FIELDS: [&[usize]; 3] = [
    &[0, 1, 3, 4, 5, 6, 7, 8, 10, 11, 12, 13, 14],
    &[0, 1, 2, 3, 4, 9, 10, 11, 17, 18, 19, 20],
    &[0, 1, 3, 4, 15, 16],
];
type Row = [String; 21];
type Change = [String; 4];
#[derive(Clone, Default, Debug, Serialize, Deserialize, PartialEq, Eq)]
pub(super) struct Catalog(Vec<Row>, Config);
#[derive(Default, Serialize, Deserialize, Debug, Clone, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
struct Config {
    disabled: bool,
    title: String,
    location: String,
    location_first: bool,
}
impl Config {
    fn validate(&self) -> Result<()> {
        if !text_ok(&self.title)
            || !text_ok(&self.location)
            || !self.title.is_empty() && self.title == self.location
        {
            return Err(BAD);
        }
        Ok(())
    }
    fn describe(&self) -> String {
        format!(
            "{} • titre « {} » • lieu « {} » • priorité {}",
            if self.disabled {
                "Désactivé"
            } else {
                "Actif"
            },
            if self.title.is_empty() {
                "automatique"
            } else {
                &self.title
            },
            self.location,
            if self.location_first { "lieu" } else { "titre" }
        )
    }
}

fn key(s: &str) -> String {
    plain(s).chars().filter(|c| c.is_alphanumeric()).collect()
}
fn words(s: &str) -> String {
    plain(s)
        .split(|c: char| !c.is_alphanumeric())
        .filter(|w| !w.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
}
fn terms(s: &str) -> impl Iterator<Item = &str> {
    s.split(['|', ';']).map(str::trim).filter(|s| !s.is_empty())
}
fn kind(s: &str) -> Result<usize> {
    match key(s).as_str() {
        "" | "ville" => Ok(0),
        "site" => Ok(1),
        "batiment" => Ok(2),
        _ => Err(BAD),
    }
}
fn label(row: &Row) -> String {
    format!(
        "{}:{}",
        PREFIX[kind(&row[0]).expect("validated type")],
        row[1]
    )
}
fn text_ok(s: &str) -> bool {
    s.encode_utf16().count() <= 120 && !s.chars().any(char::is_control)
}
fn guid(id: &str) -> Result<String> {
    let compact = id.replace('-', "").to_ascii_lowercase();
    if !team::identifier(&compact)
        || compact.bytes().all(|c| c == b'0')
        || !(id.len() == 32
            || id.len() == 36 && [8, 13, 18, 23].iter().all(|&i| id.as_bytes()[i] == b'-'))
    {
        return Err(BAD);
    }
    Ok(compact)
}
fn coord(s: &str, limit: f64) -> Result<String> {
    if s.is_empty() {
        return Ok(String::new());
    }
    let v = s.strip_prefix('\'').unwrap_or(s);
    if v.contains(['e', 'E']) {
        return Err(BAD);
    }
    let x = v.replace(',', ".").parse::<f64>().map_err(|_| BAD)?;
    if !x.is_finite() || x.abs() > limit {
        return Err(BAD);
    }
    Ok(x.to_string())
}
#[derive(Serialize, Deserialize)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
struct Opening {
    day: u8,
    from: String,
    until: String,
}
fn openings(s: &str) -> Result<String> {
    let hours: Vec<Opening> =
        serde_json::from_str(if s.is_empty() { "[]" } else { s }).map_err(|_| BAD)?;
    let time = |v: &str| v.len() == 5 && chrono::NaiveTime::parse_from_str(v, "%H:%M").is_ok();
    if hours.len() > 28
        || hours
            .iter()
            .any(|h| h.day > 6 || !time(&h.from) || !time(&h.until) || h.from >= h.until)
    {
        return Err(BAD);
    }
    serde_json::to_string(&hours).map_err(|_| BAD)
}
fn position(row: &Row) -> Result<Place> {
    Place::parse(&row[3], &label(row), &row[10], &row[11])
}
impl Catalog {
    pub(super) fn empty(&self) -> bool {
        self.0.is_empty() && self.1 == Config::default()
    }
    fn validate(&self) -> Result<()> {
        self.1.validate()?;
        let mut keys = BTreeSet::new();
        let mut seen = BTreeSet::new();
        let mut counts = [0usize; 3];
        for row in &self.0 {
            let k = kind(&row[0])?;
            counts[k] += 1;
            if row[0] != TYPES[k]
                || !keys.insert((k, guid(&row[1])?))
                || counts[k] > [1000, 2000, 5000][k]
                || key(&row[3]).is_empty()
            {
                return Err(BAD);
            }
            seen.insert((k, row[1].as_str()));
            for (i, s) in row.iter().enumerate() {
                if s.is_empty() {
                    continue;
                }
                if !FIELDS[k].contains(&i) || s.trim() != s || s.starts_with("~glpi-") {
                    return Err(BAD);
                }
                let valid = match i {
                    4 | 12 => {
                        terms(s).count() <= 12 && terms(s).all(|t| text_ok(t) && !key(t).is_empty())
                    }
                    10 | 11 => coord(s, if i == 10 { 90. } else { 180. })? == *s,
                    13 => rules(s).is_ok(),
                    14 => {
                        s.len() <= 6000
                            && s.split('/').count() <= 12
                            && s.split('/').all(|t| text_ok(t.trim()))
                            && !s.chars().any(char::is_control)
                    }
                    17 => openings(s)? == *s,
                    18 => {
                        terms(s).count() <= 366
                            && terms(s).all(|d| {
                                d.len() == 10
                                    && chrono::NaiveDate::parse_from_str(d, "%Y-%m-%d").is_ok()
                            })
                    }
                    _ => text_ok(s),
                };
                if !valid {
                    return Err(BAD);
                }
            }
            if k != 2 {
                position(row)?;
            }
            if k == 0 && row[13].is_empty() || k == 1 && row[17].is_empty() {
                return Err(BAD);
            }
        }
        for r in &self.0 {
            if (!r[2].is_empty() && !seen.contains(&(0, r[2].as_str())))
                || (r[0] == TYPES[2] && !seen.contains(&(1, r[15].as_str())))
            {
                return Err(PARENT);
            }
        }
        Ok(())
    }
    pub(super) fn verify_map(&self, places: &[Place]) -> Result<()> {
        if self.empty() {
            return Ok(());
        }
        self.validate()?;
        let map: BTreeMap<_, _> = places.iter().map(|p| (&p.id, p)).collect();
        for r in self.0.iter().filter(|r| r[0] != TYPES[2]) {
            let p = position(r)?;
            if map.get(&p.id).copied() != Some(&p) {
                return Err("Modifiez ce lieu depuis le brouillon du référentiel.");
            }
        }
        Ok(())
    }
    fn project(&self, baseline: &Atlas) -> Result<Atlas> {
        self.validate()?;
        let previous: BTreeSet<_> = baseline.catalog.0.iter().map(label).collect();
        let mut next = baseline.clone();
        next.places.retain(|p| !previous.contains(&p.id));
        for row in self.0.iter().filter(|r| r[0] != TYPES[2]) {
            let p = position(row)?;
            if let Some(old) = next.places.iter().find(|old| old.id == p.id) {
                if old != &p {
                    return Err("Un repère hors référentiel porte déjà cet identifiant.");
                }
            } else {
                next.places.push(p)
            }
        }
        next.catalog = self.clone();
        next.validate().map_err(
            |_| "Vérifiez les étapes de la tournée et les coordonnées avant d’appliquer.",
        )?;
        Ok(next)
    }
    fn resolve(&self, k: usize, s: &str) -> Result<String> {
        let name = key(s);
        let mut found = self
            .0
            .iter()
            .filter(|r| r[0] == TYPES[k] && (r[1] == s || key(&r[3]) == name));
        let row = found.next().ok_or(PARENT)?;
        if found.next().is_some() {
            return Err(PARENT);
        }
        Ok(row[1].clone())
    }
    fn preview(&self, text: &str) -> Result<(Self, Vec<Change>)> {
        if text.len() > LIMIT {
            return Err(BAD);
        }
        let rows = csv(text.trim_start_matches('\u{feff}'))?;
        self.merge_rows(&rows)
    }
    fn merge_rows(&self, rows: &[Vec<String>]) -> Result<(Self, Vec<Change>)> {
        let header = rows.first().ok_or(BAD)?;
        let mut indices = [None; 22];
        for (i, s) in header.iter().enumerate() {
            let col = HEADERS
                .iter()
                .copied()
                .chain(["Fusion"])
                .position(|h| key(h) == key(s))
                .ok_or(BAD)?;
            if indices[col].replace(i).is_some() {
                return Err(BAD);
            }
        }
        if indices[3].is_none() || rows.len() < 2 || rows.len() > 8001 {
            return Err(BAD);
        }
        let mut result = self.clone();
        let mut changes = vec![];
        let mut order = vec![0usize; result.0.len()];
        let mut ids: BTreeMap<_, _> = result
            .0
            .iter()
            .enumerate()
            .map(|(i, r)| (label(r), i))
            .collect();
        let mut seen = BTreeSet::new();
        let mut src = Vec::new();
        for input in &rows[1..] {
            if input.len() != header.len() {
                return Err(BAD);
            }
            let get = |j: usize| indices[j].map(|i| input[i].trim()).unwrap_or_default();
            let complete = match key(get(21)).as_str() {
                "" | "remplacer" => false,
                "completer" => true,
                _ => return Err(BAD),
            };
            src.push((
                kind(get(0))?,
                std::array::from_fn::<_, 21, _>(get),
                complete,
            ));
        }
        src.sort_by_key(|r| r.0);
        for (k, v, complete) in src {
            let mut item: Row = v.map(str::to_owned);
            item[0] = TYPES[k].into();
            let parent = if k == 2 { 15 } else { 2 };
            if k == 2 || k == 1 && !v[parent].is_empty() {
                item[parent] = result.resolve(k - 1, v[parent])?;
            }
            let by_kind = || {
                result
                    .0
                    .iter()
                    .enumerate()
                    .filter(|(_, r)| r[0] == TYPES[k])
            };
            let scoped =
                |r: &Row| k == 0 || k == 1 && indices[2].is_none() || r[parent] == item[parent];
            let name = key(v[3]);
            let old = if !v[1].is_empty() {
                ids.get(&label(&item)).copied()
            } else {
                let mut found = by_kind().filter(|(_, r)| scoped(r) && key(&r[3]) == name);
                let mut idx = found.next().map(|(i, _)| i);
                if found.next().is_some() {
                    return Err(PARENT);
                }
                if idx.is_none() && complete && k == 1 {
                    let mut a = by_kind()
                        .filter(|(_, r)| scoped(r) && terms(&r[4]).any(|t| key(t) == name));
                    idx = a.next().map(|(i, _)| i);
                    if a.next().is_some() {
                        return Err(PARENT);
                    }
                }
                idx
            };
            if complete && k < 2 && old.is_none() && by_kind().any(|(_, r)| key(&r[3]) == name) {
                return Err(PARENT);
            }
            let prev = old.map(|i| &result.0[i]);
            if item[1].is_empty() {
                item[1] = match prev {
                    Some(r) => r[1].clone(),
                    None => team::guid()?,
                };
            }
            if !seen.insert(label(&item)) {
                return Err("Même référence présente plusieurs fois.");
            }
            if k != 2 {
                item[10] = coord(v[10], 90.)?;
                item[11] = coord(v[11], 180.)?;
                if complete && item[10].is_empty() != item[11].is_empty() {
                    return Err(BAD);
                }
            }
            for i in [4, 12, 18] {
                item[i] = terms(v[i]).collect::<Vec<_>>().join(" | ");
            }
            if k == 0 {
                item[13] = serde_json::to_string(&rules(v[13])?).map_err(|_| BAD)?;
            }
            if k == 1 {
                item[17] = openings(v[17])?;
            }
            if let Some(before) = prev {
                if complete && k == 1 {
                    if before[9].is_empty()
                        && !before[10].is_empty()
                        && before[10..12] != item[10..12]
                    {
                        item[9].clear()
                    }
                    if indices[9].is_some()
                        && !before[9].is_empty()
                        && words(&before[9]) != words(v[9])
                    {
                        item[10..12].clone_from_slice(&before[10..12]);
                    }
                }
                for &j in &FIELDS[k][2..] {
                    if indices[j].is_none()
                        || complete
                            && (j == 3
                                || j == 15
                                || !(before[j].is_empty()
                                    || matches!(j, 13 | 17) && before[j] == "[]"))
                    {
                        item[j] = before[j].clone();
                    }
                }
                if complete && indices[4].is_some() {
                    let mut known = BTreeSet::new();
                    item[4] = terms(&before[4])
                        .chain(terms(v[4]))
                        .filter(|s| known.insert(words(s)))
                        .collect::<Vec<_>>()
                        .join(" | ");
                }
            }
            let status = match prev {
                None => "Ajout",
                Some(r) if r == &item => "Identique",
                _ => "Modification",
            };
            changes.push([status.into(), item[0].clone(), item[1].clone(), v[3].into()]);
            if let Some(i) = old {
                result.0[i] = item;
                order[i] = changes.len();
            } else {
                ids.insert(label(&item), result.0.len());
                order.push(changes.len());
                result.0.push(item);
            }
        }
        let mut sorted: Vec<_> = order.into_iter().zip(result.0).collect();
        sorted.sort_by_key(|(index, r)| (kind(&r[0]).unwrap_or(3), *index));
        result.0 = sorted.into_iter().map(|(_, r)| r).collect();
        result.validate()?;
        Ok((result, changes))
    }
    fn export(&self) -> Result<String> {
        self.validate()?;
        let mut out = String::from("\u{feff}");
        crate::history::csv_row(&mut out, &HEADERS)?;
        for r in &self.0 {
            crate::history::csv_row(&mut out, &r.iter().map(String::as_str).collect::<Vec<_>>())?;
            if out.len() > LIMIT {
                return Err("Export limité à 8 Mio.");
            }
            static FORMULA: std::sync::LazyLock<regex::Regex> = std::sync::LazyLock::new(|| {
                regex::Regex::new(r"^[\s\p{Cc}\p{Cf}]*[=+@-]").unwrap()
            });
            if r.iter()
                .enumerate()
                .any(|(i, s)| i != 10 && i != 11 && FORMULA.is_match(s))
            {
                return Err(
                    "Cellule de texte interprétable comme une formule. Corrigez la référence avant export.",
                );
            }
        }
        Ok(out)
    }
}

#[derive(Default, Serialize, Deserialize, Clone)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
struct Rule {
    id: String,
    term: String,
    required_terms: Vec<String>,
    excluded_terms: Vec<String>,
    context_column: String,
    priority: u8,
    position: String,
    token_position: u16,
    title_pattern: String,
}
fn rules(s: &str) -> Result<Vec<Rule>> {
    if s.len() > 48000 {
        return Err(BAD);
    }
    let list: Vec<Rule> =
        serde_json::from_str(if s.is_empty() { "[]" } else { s }).map_err(|_| BAD)?;
    let mut ids = BTreeSet::new();
    if list.len() > 16 {
        return Err(BAD);
    }
    for r in &list {
        if !r.title_pattern.is_empty() {
            return Err("Règle .NET non prise en charge. Import refusé sans altérer la carte.");
        }
        if !ids.insert(guid(&r.id)?)
            || !text_ok(&r.term)
            || key(&r.term).is_empty()
            || !text_ok(&r.context_column)
            || r.priority > 100
            || r.token_position > 10000
            || !matches!(r.position.as_str(), "start" | "end" | "any" | "token")
            || r.position == "token" && r.token_position == 0
        {
            return Err(BAD);
        }
        for v in [&r.required_terms, &r.excluded_terms] {
            if v.len() > 12 || v.iter().any(|s| !text_ok(s) || key(s).is_empty()) {
                return Err(BAD);
            }
        }
    }
    Ok(list)
}
struct Pattern<'a> {
    city: &'a str,
    site: &'a str,
    building: &'a str,
    tokens: Vec<String>,
    exclusions: &'a str,
    rule: Option<Rule>,
}
struct Matcher<'a>(BTreeMap<String, Vec<Pattern<'a>>>);
type Detection = [String; 4];
fn contains(haystack: &[&str], s: &str) -> bool {
    let needle = words(s);
    let list: Vec<_> = needle.split_whitespace().collect();
    !list.is_empty() && haystack.windows(list.len()).any(|x| x == list)
}
impl Catalog {
    fn promote(
        &self,
        id: &str,
        term: &str,
        context: &str,
        column: &str,
        rid: String,
    ) -> Result<Self> {
        let mut next = self.clone();
        let row = next
            .0
            .iter_mut()
            .find(|r| r[0] == TYPES[0] && r[1] == id)
            .ok_or(BAD)?;
        let mut list = rules(&row[13])?;
        list.push(Rule {
            id: rid,
            term: term.trim().into(),
            position: "any".into(),
            context_column: column.trim().into(),
            required_terms: if context.is_empty() {
                vec![]
            } else {
                vec![context.trim().into()]
            },
            ..Default::default()
        });
        row[13] = serde_json::to_string(&list).map_err(|_| BAD)?;
        next.validate()?;
        Ok(next)
    }
    fn matcher(&self) -> Result<Matcher<'_>> {
        let mut index = Matcher(BTreeMap::new());
        if self.1.disabled {
            return Ok(index);
        }
        let refs: BTreeMap<_, _> = self
            .0
            .iter()
            .map(|r| ((r[0].as_str(), r[1].as_str()), r))
            .collect();
        for row in &self.0 {
            let k = kind(&row[0])?;
            let parent = if k == 2 {
                refs.get(&(TYPES[1], row[15].as_str()))
                    .copied()
                    .ok_or(PARENT)?
            } else {
                row
            };
            let city = if k == 0 { &row[1] } else { &parent[2] };
            let site = if k == 0 { "" } else { &parent[1] };
            let building = if k == 2 { row[1].as_str() } else { "" };
            let exclusions = refs
                .get(&(TYPES[0], city.as_str()))
                .map_or("", |r| r[12].as_str());
            let mut add = |s: &str, rule: Option<Rule>| {
                let tokens: Vec<_> = words(s).split_whitespace().map(str::to_owned).collect();
                if let Some(first) = tokens.first() {
                    index.0.entry(first.clone()).or_default().push(Pattern {
                        city,
                        site,
                        building,
                        tokens,
                        exclusions,
                        rule,
                    })
                }
            };
            let rules = rules(&row[13])?;
            for term in std::iter::once(row[3].as_str()).chain(terms(&row[4])) {
                if !rules.iter().any(|r| words(&r.term) == words(term)) {
                    add(term, None);
                }
            }
            for rule in rules {
                add(&rule.term, Some(rule.clone()));
            }
        }
        Ok(index)
    }
}
impl Matcher<'_> {
    fn detect(&self, title: &str, context: &[(&str, &str)]) -> Result<Detection> {
        if title.encode_utf16().count() > 20000
            || context.len() > 32
            || context
                .iter()
                .any(|(k, v)| k.trim().is_empty() || !text_ok(k) || v.encode_utf16().count() > 2000)
        {
            return Err(BAD);
        }
        let hit = |s: &str, c: &str, p: &str, b: &str| [s.into(), c.into(), p.into(), b.into()];
        let none = hit("Unmatched", "", "", "");
        let ambiguous = hit("Ambiguous", "", "", "");
        if self.0.is_empty() {
            return Ok(none);
        }
        if title.trim().is_empty() {
            return Ok(hit("TitleUnavailable", "", "", ""));
        }
        let input = words(title);
        let tokens: Vec<_> = input.split_whitespace().collect();
        let mut longest = [vec![0; tokens.len()], vec![0; tokens.len()]];
        let mut hits = vec![];
        let mut checks = 0usize;
        for (start, w) in tokens.iter().enumerate() {
            let Some(list) = self.0.get(*w) else { continue };
            for p in list {
                checks += 1;
                if checks > 100000 {
                    return Err("Trop de correspondances pour ce titre.");
                }
                let end = start + p.tokens.len();
                if end > tokens.len()
                    || !tokens[start..end]
                        .iter()
                        .copied()
                        .eq(p.tokens.iter().map(String::as_str))
                    || terms(p.exclusions).any(|s| contains(&tokens, s))
                {
                    continue;
                }
                let mut known = true;
                let mut priority = 0;
                if let Some(rule) = &p.rule {
                    priority = rule.priority;
                    if match rule.position.as_str() {
                        "start" => start != 0,
                        "end" => end != tokens.len(),
                        "token" => start + 1 != usize::from(rule.token_position),
                        _ => false,
                    } {
                        continue;
                    }
                    let line;
                    let ctx = if rule.context_column.is_empty() {
                        tokens.as_slice()
                    } else {
                        let mut relevant =
                            context.iter().filter(|(k, _)| *k == rule.context_column);
                        let raw = relevant.next().map(|(_, v)| *v).unwrap_or_default();
                        known = !raw.trim().is_empty() && relevant.next().is_none();
                        line = words(raw);
                        &line.split_whitespace().collect::<Vec<_>>()
                    };
                    if known
                        && (rule.excluded_terms.iter().any(|s| contains(ctx, s))
                            || rule.required_terms.iter().any(|s| !contains(ctx, s)))
                    {
                        continue;
                    }
                }
                let group = usize::from(!p.site.is_empty());
                for n in &mut longest[group][start..end] {
                    *n = (*n).max(p.tokens.len())
                }
                hits.push((start, end, group, p, priority, known));
                if hits.len() > 20000 {
                    return Err(BAD);
                }
            }
        }
        hits.retain(|&(a, b, g, _, _, _)| longest[g][a..b].iter().all(|&n| n == b - a));
        let priority = hits
            .iter()
            .filter(|h| h.2 == 0)
            .map(|h| h.4)
            .max()
            .unwrap_or_default();
        let (mut cities, mut sites, mut buildings) =
            (BTreeSet::new(), BTreeSet::new(), BTreeSet::new());
        let (mut standalone, mut known) = (false, false);
        for (_, _, g, p, pr, accepted) in hits {
            if g == 0 && pr < priority {
                continue;
            }
            known |= accepted;
            if !p.city.is_empty() {
                cities.insert(p.city);
            }
            if g == 1 {
                standalone |= p.city.is_empty();
                sites.insert(p.site);
                if !p.building.is_empty() {
                    buildings.insert(p.building);
                }
            }
        }
        let one = |set: &BTreeSet<&str>| {
            if set.len() == 1 {
                set.first().unwrap().to_string()
            } else {
                String::new()
            }
        };
        let site = one(&sites);
        let building = if site.is_empty() {
            String::new()
        } else {
            one(&buildings)
        };
        if standalone {
            return Ok(if site.is_empty() {
                ambiguous
            } else {
                hit("SiteOnly", "", &site, &building)
            });
        }
        if cities.is_empty() {
            return Ok(none);
        }
        if cities.len() != 1 || !known {
            return Ok(ambiguous);
        }
        Ok(hit("Matched", &one(&cities), &site, &building))
    }
}

pub(crate) mod patch;
pub struct Draft {
    patch: Option<patch::Patch>,
    site: String,
    version: u64,
    base: Atlas,
    book: Catalog,
    sequence: u64,
    import: Option<(String, Catalog, Vec<Change>)>,
    review: Option<(String, Option<u64>, Vec<String>)>,
}
pub struct Page<'a> {
    pub generation: u64,
    pub columns: &'a [String],
    pub rows: &'a [Vec<String>],
}
pub struct Request<'a> {
    pub action: usize,
    pub text: &'a str,
    pub page: Option<Page<'a>>,
    pub store: &'a mut Store,
    pub role: fn() -> Role,
    pub confirm: &'a dyn Fn(&str) -> Result<()>,
}
fn page(input: &str, items: &[String]) -> Result<String> {
    let n = if input.is_empty() {
        1
    } else {
        input.parse::<usize>().map_err(|_| BAD)?
    };
    let count = items.len().div_ceil(20).max(1);
    if n == 0 || n > count {
        return Err("Page inexistante.");
    }
    let start = (n - 1) * 20;
    Ok(format!(
        "{} résultat(s) • page {n}/{count}\r\n{}",
        items.len(),
        items[start..(start + 20).min(items.len())].join("\r\n")
    ))
}
fn path(s: &str) -> Result<&Path> {
    let p = Path::new(s);
    if !p.is_absolute()
        || p.extension()
            .and_then(|v| v.to_str())
            .is_none_or(|v| !v.eq_ignore_ascii_case("csv"))
        || p.components().any(
            |c| matches!(c,std::path::Component::Normal(x) if x.to_string_lossy().contains(':')),
        )
    {
        return Err("Indiquez le chemin absolu d’un fichier CSV.");
    }
    team::directory(p.parent().ok_or(BAD)?)?;
    Ok(p)
}
fn token() -> Result<String> {
    Ok(team::guid()?[..12].to_owned())
}
fn describe(value: &Detection) -> String {
    let status = match value[0].as_str() {
        "Matched" => "Ville reconnue",
        "SiteOnly" => "Site sans commune",
        "Ambiguous" => "Ambigu",
        "TitleUnavailable" => "Titre vide",
        _ => "Sans correspondance",
    };
    let mut parts = vec![status.to_string()];
    for (field, id) in PREFIX.iter().zip(&value[1..]) {
        if !id.is_empty() {
            parts.push(format!("{field}:{id}"))
        }
    }
    parts.join(" • ")
}
impl Catalog {
    fn rows(&self) -> BTreeMap<String, &Row> {
        self.0.iter().map(|r| (label(r), r)).collect()
    }
    fn diff(&self, base: &Self, page: Option<&Page<'_>>, title: &str) -> Result<Vec<String>> {
        let old = base.rows();
        let new = self.rows();
        let mut lines = vec![];
        if self.1 != base.1 {
            lines.push(format!(
                "Réglages • {} → {}",
                base.1.describe(),
                self.1.describe()
            ))
        }
        for (id, r) in &old {
            if !new.contains_key(id) {
                lines.push(format!("Retrait • {id} • {}", r[3]))
            }
        }
        for (id, r) in new {
            match old.get(&id) {
                None => lines.push(format!("Ajout • {id} • {}", r[3])),
                Some(before) if *before != r => {
                    let fields = HEADERS
                        .iter()
                        .enumerate()
                        .filter(|(i, _)| before[*i] != r[*i])
                        .map(|(_, h)| *h)
                        .collect::<Vec<_>>()
                        .join(", ");
                    lines.push(format!("Modification • {id} • {} • {fields}", r[3]))
                }
                _ => (),
            }
        }
        if let Some(page) = page {
            let before = base.reader(page.columns, title)?;
            let after = self.reader(page.columns, title)?;
            let mut changed = 0;
            for (i, row) in page.rows.iter().enumerate() {
                if row.len() != page.columns.len() {
                    return Err(BAD);
                }
                let a = before.read(row)?;
                let b = after.read(row)?;
                if a != b {
                    changed += 1;
                    lines.push(format!(
                        "Ticket ligne {} • {}  →  {}",
                        i + 1,
                        describe(&a),
                        describe(&b)
                    ));
                }
            }
            lines.insert(
                0,
                format!(
                    "Page courante • {changed} attribution(s) modifiée(s) sur {} lignes.",
                    page.rows.len()
                ),
            );
        } else {
            lines.insert(
                0,
                "Aucune liste ouverte • comparaison du dictionnaire seul.".into(),
            )
        }
        Ok(lines)
    }
}
impl Draft {
    fn open(store: &Store) -> Self {
        Self {
            site: store.scope().to_owned(),
            version: store.revision(),
            base: store.atlas().clone(),
            book: store.atlas().catalog.clone(),
            sequence: 0,
            patch: None,
            import: None,
            review: None,
        }
    }
    fn check(&self, store: &Store) -> Result<()> {
        if store.scope() != self.site
            || store.revision() != self.version
            || *store.atlas() != self.base
        {
            return Err(
                "La carte ou le registre a changé. Réinitialisez le brouillon pour repartir de l’état actuel.",
            );
        }
        Ok(())
    }
    fn state(&self) -> String {
        let mut counts = [0; 3];
        for row in &self.book.0 {
            counts[kind(&row[0]).unwrap()] += 1
        }
        format!(
            "{}\r\nRévision {} • brouillon {} • {} ville(s) • {} site(s) • {} bâtiment(s)\r\n{}\r\nImport • {}    Simulation • {}",
            self.book.1.describe(),
            self.version,
            self.sequence,
            counts[0],
            counts[1],
            counts[2],
            if self.book == self.base.catalog {
                "Identique à la carte enregistrée."
            } else {
                "Brouillon modifié, non enregistré."
            },
            self.import
                .as_ref()
                .map(|x| x.0.as_str())
                .unwrap_or("aucun"),
            self.review
                .as_ref()
                .map(|x| x.0.as_str())
                .unwrap_or("aucune")
        )
    }
    fn replace(&mut self, new: Catalog) -> Result<String> {
        new.validate()?;
        self.sequence = self.sequence.checked_add(1).ok_or(BAD)?;
        self.patch = None;
        self.book = new;
        self.import = None;
        self.review = None;
        Ok(self.state())
    }
    fn remove(&self, id: &str) -> Result<Catalog> {
        let row = self.book.0.iter().find(|r| label(r) == id).ok_or(BAD)?;
        if self
            .book
            .0
            .iter()
            .any(|r| row[0] == TYPES[0] && r[2] == row[1] || row[0] == TYPES[1] && r[15] == row[1])
            || self.base.tour.iter().any(|s| s == id)
        {
            return Err("Détachez d’abord les sites, bâtiments ou étapes associés.");
        }
        let mut next = self.book.clone();
        next.0.retain(|r| label(r) != id);
        Ok(next)
    }
    fn import_page(&self, s: &str) -> Result<String> {
        let (token, _, changes) = self.import.as_ref().ok_or(STALE)?;
        let count = |status: &str| changes.iter().filter(|c| c[0] == status).count();
        let rows: Vec<_> = changes.iter().map(|c| c.join(" • ")).collect();
        Ok(format!(
            "Code de fusion • {token}\r\n{} ajouts • {} modifications • {} identiques\r\n{}",
            count("Ajout"),
            count("Modification"),
            count("Identique"),
            page(s, &rows)?
        ))
    }
    fn review_page(&self, s: &str) -> Result<String> {
        let (token, _, rows) = self.review.as_ref().ok_or(STALE)?;
        Ok(format!(
            "Code d’application • {token}\r\n{}",
            page(s, rows)?
        ))
    }
    pub fn run(slot: &mut Option<Self>, req: Request<'_>) -> Result<String> {
        let Request {
            action,
            text,
            page: source,
            store,
            role,
            confirm,
        } = req;
        require(role(), true)?;
        if slot.as_ref().is_some_and(|s| s.site != store.scope()) {
            *slot = None
        }
        let draft = slot.get_or_insert_with(|| Self::open(store));
        let approve = |message: &str| -> Result<()> {
            confirm(message)?;
            require(role(), true)
        };
        if action == 26 {
            approve(
                "Abandonner ce brouillon et les simulations sans modifier la carte enregistrée ?",
            )?;
            *draft = Self::open(store);
            return Ok(draft.state());
        }
        draft.check(store)?;
        match action {
            31..=36 => draft.distribution(action, text, store, role, &approve),
            14 => Ok(draft.state()),
            15 => {
                let (q, n) = text.rsplit_once(';').unwrap_or((text, ""));
                let q = plain(q);
                let items = draft
                    .book
                    .0
                    .iter()
                    .filter(|r| q.is_empty() || r.iter().any(|s| plain(s).contains(&q)))
                    .map(|r| format!("{} • {} • {}", label(r), r[3], r[4]))
                    .collect::<Vec<_>>();
                page(n.trim(), &items)
            }
            16 => {
                let r = draft.book.0.iter().find(|r| label(r) == text).ok_or(BAD)?;
                Ok(HEADERS
                    .iter()
                    .zip(r)
                    .filter(|(_, s)| !s.is_empty())
                    .map(|(h, s)| format!("{h} • {s}"))
                    .collect::<Vec<_>>()
                    .join("\r\n"))
            }
            17 => {
                let rows = csv(text)?;
                if rows.len() != 1 || rows[0].len() != 7 {
                    return Err(help(action));
                }
                let (next, changes) = draft.book.preview(&format!(
                    "Type;Id;Nom;VilleId;SiteId;Latitude;Longitude\n{text}"
                ))?;
                approve(&format!(
                    "Intégrer au brouillon ?\n{}\n{text}",
                    changes[0].join(" • ")
                ))?;
                draft.replace(next)
            }
            18 => {
                let next = draft.remove(text)?;
                approve(&format!("Retirer uniquement du brouillon ?\n{text}"))?;
                draft.replace(next)
            }
            19 => {
                draft.import = None;
                let data = team::read(path(text)?, LIMIT)?;
                let (next, changes) = draft
                    .book
                    .preview(std::str::from_utf8(&data).map_err(|_| BAD)?)?;
                draft.import = Some((token()?, next, changes));
                draft.import_page("")
            }
            20 => draft.import_page(text),
            21 => {
                let (key, next, changes) = draft.import.as_ref().ok_or(STALE)?;
                if key != text {
                    return Err(STALE);
                }
                approve(&format!(
                    "Fusionner les {} lignes comparées dans le brouillon ?\nCode {key}",
                    changes.len()
                ))?;
                draft.replace(next.clone())
            }
            22 => {
                let mut input = text.lines();
                let title = input.next().unwrap_or_default();
                let ctx = input
                    .map(|s| s.split_once('=').ok_or(BAD))
                    .collect::<Result<Vec<_>>>()?;
                Ok(describe(&draft.book.matcher()?.detect(title, &ctx)?))
            }
            23 => {
                draft.review = None;
                draft.book.project(&draft.base)?;
                let lines = draft
                    .book
                    .diff(&draft.base.catalog, source.as_ref(), text)?;
                draft.review = Some((token()?, source.map(|p| p.generation), lines));
                draft.review_page("")
            }
            24 => draft.review_page(text),
            25 => {
                let (code, generation, lines) = draft.review.as_ref().ok_or(STALE)?;
                if code != text || *generation != source.map(|p| p.generation) {
                    return Err(STALE);
                }
                if draft.base.catalog == draft.book {
                    return Err("Le référentiel est inchangé.");
                }
                let next = draft.book.project(&draft.base)?;
                approve(&format!(
                    "Sauvegarder puis appliquer ce référentiel local ?\n{}\n{}\n{} repères sur la carte après application.",
                    draft.state(),
                    lines[0],
                    next.places.len()
                ))?;
                draft.check(store)?;
                let name = store.backup(role())?;
                *store.edit() = next;
                if let Err(e) = store.save(role(), true) {
                    *store.edit() = draft.base.clone();
                    return Err(e);
                }
                *draft = Self::open(store);
                Ok(format!(
                    "Carte enregistrée • sauvegarde {name}\r\n{}",
                    draft.state()
                ))
            }
            27 => {
                let file = path(text)?;
                let data = draft.book.export()?;
                approve(&format!(
                    "Exporter les {} références du brouillon (coordonnées et contacts compris) sans ticket ?\n{text}",
                    draft.book.0.len()
                ))?;
                team::write(file, data.as_bytes(), false)?;
                Ok("CSV du référentiel enregistré.".into())
            }
            28 => {
                let parts: Vec<_> = text.split(';').map(str::trim).collect();
                let [id, term, context, column] = parts[..] else {
                    return Err(help(action));
                };
                let next = draft.book.promote(
                    id.strip_prefix("city:").unwrap_or(id),
                    term,
                    context,
                    column,
                    team::guid()?,
                )?;
                approve(&format!("Ajouter la règle manuelle au brouillon ?\n{text}"))?;
                draft.replace(next)
            }
            29 => {
                let fields: Vec<_> = text.split(';').map(str::trim).collect();
                let [on, title, location, priority] = fields[..] else {
                    return Err(help(action));
                };
                let mut next = draft.book.clone();
                next.1 = Config {
                    disabled: match on {
                        "oui" => false,
                        "non" => true,
                        _ => return Err(help(action)),
                    },
                    title: title.into(),
                    location: location.into(),
                    location_first: match priority {
                        "titre" => false,
                        "lieu" if !location.is_empty() => true,
                        _ => return Err(help(action)),
                    },
                };
                next.1.validate()?;
                approve(&format!(
                    "Changer la détection dans le brouillon ?\n{}",
                    next.1.describe()
                ))?;
                draft.replace(next)
            }
            _ => Err(BAD),
        }
    }
}
pub fn help(i: usize) -> &'static str {
    match i {
        14 => {
            "Brouillon local en mémoire. Changer de site ou se déconnecter l’efface. Seule l’application après simulation modifie la carte."
        }
        15 => {
            "Recherche facultative ; page. Exemple • atelier;2. Laissez vide pour la première page."
        }
        16 | 18 => "Identifiant complet de la liste, avec son préfixe city:, site: ou building:.",
        17 => {
            "Type;Id;Nom;VilleId;SiteId;Latitude;Longitude. Id sans préfixe, vide pour créer ou rechercher par nom. Une commune ou des coordonnées vides les retirent. Exemple • Ville;;Lyon;;;45,76;4,83"
        }
        19 => {
            "Chemin absolu du CSV UTF-8. Séparateur point-virgule. Import limité à 8 Mio. Aucun changement avant confirmation."
        }
        20 | 24 => "Numéro de page. Laissez vide pour afficher la première.",
        21 => "Recopiez le code de fusion affiché dans le comparatif CSV.",
        22 => "Titre à tester. Contexte facultatif en lignes suivantes au format Colonne=Valeur.",
        23 => {
            "La simulation compare les repères et, si une liste est ouverte, ses tickets. Colonne de titre facultative."
        }
        25 => "Recopiez le code d’application de la dernière simulation.",
        26 => "Recharger la carte actuelle et abandonner les changements du brouillon.",
        27 => "Chemin absolu du nouveau fichier CSV. Les repères libres sont exclus.",
        28 => {
            "VilleId;terme;contexte requis;colonne de contexte. Les deux derniers champs sont facultatifs. Exemple • identifiant;Dépôt;livraison;"
        }
        29 => {
            "Actif (oui/non);colonne de titre (vide pour automatique);colonne de lieu (facultative);priorité (titre/lieu). Exemple • oui;Titre;Localisation;lieu"
        }
        30 => {
            "Choisissez le manifeste SHA256SUMS.txt ou GLPI-Pilot-Sites.sha256. Le chemin proposé reste à enregistrer."
        }
        31 => {
            "Chemin absolu du dossier de diffusion. Saisie vide pour le détacher après confirmation."
        }
        32 => {
            "Édition recherchée • PROD-LIGHT, PROD ou correctif. Lecture seule, aucune installation."
        }
        33 => {
            "Dossier local de préparation. Crée un sous-dossier contenant le CSV v1 et son empreinte."
        }
        34 => {
            "Comparer le correctif des sites du dossier enregistré aux données locales. Abandonnez ou appliquez le brouillon avant la comparaison."
        }
        35 => "Numéro de page du comparatif. Le code est valable 30 minutes.",
        36 => {
            "Code affiché par le comparatif. Nouvelle vérification avant la sauvegarde et l’application."
        }
        _ => BAD,
    }
}

struct Reader<'a> {
    matcher: Matcher<'a>,
    columns: &'a [String],
    title: Option<usize>,
    location: Option<usize>,
    location_first: bool,
}
impl Catalog {
    fn reader<'a>(&'a self, columns: &'a [String], override_title: &str) -> Result<Reader<'a>> {
        let matcher = self.matcher()?;
        let title = if override_title.is_empty() {
            &self.1.title
        } else {
            override_title
        };
        let inactive = matcher.0.is_empty();
        let column = |name: &str| -> Result<Option<usize>> {
            if inactive {
                return Ok(None);
            }
            let mut ids = columns
                .iter()
                .enumerate()
                .filter(|(_, s)| {
                    if name.is_empty() {
                        matches!(key(s).as_str(), "titre" | "title" | "nom" | "name")
                    } else {
                        **s == name
                    }
                })
                .map(|(i, _)| i);
            let col = ids.next();
            if col.is_none() || ids.next().is_some() {
                return Err(
                    "Choisissez une colonne unique de la page pour le titre et, si nécessaire, le lieu.",
                );
            }
            Ok(col)
        };
        Ok(Reader {
            matcher,
            columns,
            title: column(title)?,
            location: if self.1.location.is_empty() {
                None
            } else {
                column(&self.1.location)?
            },
            location_first: self.1.location_first,
        })
    }
}
impl Reader<'_> {
    fn read(&self, row: &[String]) -> Result<Detection> {
        if self.columns.len() != row.len() {
            return Err(BAD);
        }
        let Some(t) = self.title else {
            return self.matcher.detect("", &[]);
        };
        let ctx = self
            .columns
            .iter()
            .zip(row)
            .map(|(k, v)| (k.as_str(), v.as_str()))
            .collect::<Vec<_>>();
        let mut result = self.matcher.detect(&row[t], &ctx)?;
        if let Some(l) = self.location {
            let value = self.matcher.detect(&row[l], &ctx)?;
            if (self.location_first
                || matches!(result[0].as_str(), "Unmatched" | "TitleUnavailable"))
                && !matches!(value[0].as_str(), "Unmatched" | "TitleUnavailable")
            {
                result = value
            }
        }
        Ok(result)
    }
}
impl Atlas {
    pub fn review(
        &self,
        source: Page<'_>,
        detail: bool,
        input: &str,
    ) -> Result<(Vec<Place>, String)> {
        if self.catalog.1.disabled || self.catalog.0.is_empty() {
            return Err("Activez un référentiel dans Administration avant de relire la page.");
        }
        let (filter, term, n) = if detail {
            ("all", "", input)
        } else {
            let mut p = input.split(';').map(str::trim);
            let filter = p.next().filter(|s| !s.is_empty()).unwrap_or("review");
            if !matches!(
                filter,
                "review" | "all" | "matched" | "unmatched" | "ambiguous"
            ) {
                return Err("Filtre de localisation inconnu.");
            }
            let term = p.next().unwrap_or_default();
            let page = p.next().unwrap_or_default();
            if p.next().is_some() || !text_ok(term) {
                return Err(BAD);
            }
            (filter, term, page)
        };
        let row_id = if detail {
            Some(
                n.parse::<usize>()
                    .ok()
                    .filter(|&i| i > 0 && i <= source.rows.len())
                    .ok_or("Numéro de ligne hors de la page.")?,
            )
        } else {
            None
        };
        let reader = self.catalog.reader(source.columns, "")?;
        let col = reader.title.ok_or(BAD)?;
        let id = source
            .columns
            .iter()
            .position(|name| matches!(key(name).as_str(), "id" | "numero" | "ticketid"));
        let names = self.catalog.rows();
        let points: BTreeMap<_, _> = self.places.iter().map(|p| (&p.id, p)).collect();
        let mut selected = BTreeMap::new();
        let mut list = vec![];
        let (mut matched, mut unknown, mut ambiguous) = (0, 0, 0);
        let query = plain(term);
        for (i, row) in source.rows.iter().enumerate() {
            if row_id.is_some_and(|j| j != i + 1) {
                continue;
            }
            let hit = reader.read(row)?;
            let group = match hit[0].as_str() {
                "Ambiguous" => {
                    ambiguous += 1;
                    "ambiguous"
                }
                "Matched" | "SiteOnly" => {
                    matched += 1;
                    "matched"
                }
                _ => {
                    unknown += 1;
                    "unmatched"
                }
            };
            if filter != "all" && filter != group && (filter != "review" || group == "matched") {
                continue;
            }
            let labels = PREFIX
                .iter()
                .zip(&hit[1..])
                .filter_map(|(prefix, k)| {
                    names.get(&format!("{prefix}:{k}")).map(|r| r[3].as_str())
                })
                .collect::<Vec<_>>()
                .join(" / ");
            let ticket = id.map(|j| row[j].as_str()).unwrap_or_default();
            if !query.is_empty()
                && ![ticket, &row[col], &labels]
                    .iter()
                    .any(|s| plain(s).contains(&query))
            {
                continue;
            }
            for (prefix, key) in [("site", &hit[2]), ("city", &hit[1])] {
                if let Some(p) = points
                    .get(&format!("{prefix}:{key}"))
                    .filter(|p| p.lat.is_some())
                {
                    selected.insert(&p.id, (*p).clone());
                    break;
                }
            }
            list.push(format!(
                "Ligne {} • {} • {} • {} • {}",
                i + 1,
                ticket,
                row[col].chars().take(2000).collect::<String>(),
                labels,
                describe(&hit)
            ));
            if detail {
                for (field, v) in source.columns.iter().zip(row).take(100) {
                    list.push(format!(
                        "{field} • {}",
                        v.chars().take(2000).collect::<String>()
                    ))
                }
            }
        }
        let message = if detail {
            list.join("\r\n")
        } else {
            format!(
                "{matched} reconnues • {unknown} sans lieu • {ambiguous} ambiguës\r\n{}",
                page(n, &list)?
            )
        };
        Ok((selected.into_values().collect(), message))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn imports_export_and_detection_against_631() {
        let data: serde_json::Value =
            serde_json::from_str(include_str!("../../../parity/terrain.json")).unwrap();
        let mut catalog = Catalog::default();
        let cases = data["cases"].as_array().unwrap();
        assert_eq!(cases.len(), 20);
        for case in cases {
            let text = case["input"].as_str().unwrap();
            let result = catalog.preview(text);
            if case["changes"].is_null() {
                assert!(result.is_err(), "{text}")
            } else {
                let (next, changes) = result.unwrap_or_else(|e| panic!("{text} {e}"));
                assert_eq!(case["changes"], serde_json::json!(changes), "{text}");
                catalog = next;
            }
            let rows = csv(catalog.export().unwrap().trim_start_matches('\u{feff}')).unwrap();
            assert_eq!(case["headers"], serde_json::json!(rows[0]));
            assert_eq!(case["rows"], serde_json::json!(catalog.0), "{text}");
            if !catalog.empty() {
                assert_eq!(
                    Catalog::default()
                        .preview(&catalog.export().unwrap())
                        .unwrap()
                        .0,
                    catalog
                );
            }
        }
        let promoted = catalog
            .promote(
                &"1".repeat(32),
                "Entrepôt",
                "Informatique",
                "",
                "6".repeat(32),
            )
            .unwrap();
        for (a, b) in promoted.0.iter().zip(data["promoted"].as_array().unwrap()) {
            if a[0] == TYPES[0] {
                let parse = |s: &str| serde_json::from_str::<serde_json::Value>(s).unwrap();
                assert_eq!(parse(&a[13]), parse(b[13].as_str().unwrap()));
            }
        }
        let m = promoted.matcher().unwrap();
        let cases = data["detection"].as_array().unwrap();
        assert_eq!(cases.len(), 16);
        for sample in cases {
            let title = sample["title"].as_str().unwrap();
            assert_eq!(
                sample["expected"],
                serde_json::json!(m.detect(title, &[]).unwrap()),
                "{title}"
            );
        }
        assert_eq!(
            promoted.preview(&promoted.export().unwrap()).unwrap().0,
            promoted
        );
    }
    #[test]
    fn opening_context_and_unsafe_input() {
        let (a, _) = Catalog::default().preview("Nom\nParis").unwrap();
        let a = a
            .promote(&a.0[0][1], "Pôle", "Paris", "Lieu", team::guid().unwrap())
            .unwrap();
        let m = a.matcher().unwrap();
        for (ctx, expected) in [
            (vec![], "Ambiguous"),
            (vec![("Lieu", "Paris")], "Matched"),
            (vec![("Lieu", "Lille")], "Unmatched"),
            (vec![("Lieu", "Paris"), ("Lieu", "Lille")], "Ambiguous"),
        ] {
            assert_eq!(m.detect("Pôle", &ctx).unwrap()[0], expected);
        }
        assert!(
            a.preview("Type;Nom;Latitude;Longitude\nSite;Hall;NaN;2")
                .is_err()
        );
        assert!(a.preview("Nom;Regles\nParis;[{}]").is_err());
        assert!(
            a.preview("Type;Nom;Fermetures\nSite;Dépôt;2026-02-29")
                .is_err()
        );
        assert!(a.preview("Nom\n=FORMULE").unwrap().0.export().is_err());
        assert!(openings(r#"[{"Day":2,"From":"07:00","Until":"16:00"}]"#).is_ok());
        assert!(openings(r#"[{"Day":2,"From":"18:00","Until":"16:00"}]"#).is_err());
    }

    fn admin() -> Role {
        Role::Admin
    }
    fn run(
        slot: &mut Option<Draft>,
        store: &mut Store,
        action: usize,
        text: &str,
    ) -> Result<String> {
        Draft::run(
            slot,
            Request {
                store,
                action,
                text,
                page: None,
                role: admin,
                confirm: &|_| Ok(()),
            },
        )
    }
    #[test]
    fn confirmed_changes_only_with_rights_and_fresh_revision() {
        let root = std::env::temp_dir().join(format!("glpi-terrain-{}", team::guid().unwrap()));
        let mut store = Store::open(&root, "fixture", admin()).unwrap();
        let mut slot = None;
        let input = "Ville;;Lyon;;;45,7;4,8";
        for role in [Role::Tech, Role::User] {
            assert!(crate::workspace::require(role, true).is_err());
        }
        assert!(
            Draft::run(
                &mut slot,
                Request {
                    store: &mut store,
                    action: 17,
                    text: input,
                    page: None,
                    role: || Role::Tech,
                    confirm: &|_| panic!()
                }
            )
            .is_err()
        );
        assert!(slot.is_none());
        assert!(
            Draft::run(
                &mut slot,
                Request {
                    store: &mut store,
                    action: 17,
                    text: input,
                    page: None,
                    role: admin,
                    confirm: &|_| Err("annulé")
                }
            )
            .is_err()
        );
        assert!(slot.as_ref().unwrap().book.empty());
        run(&mut slot, &mut store, 17, input).unwrap();
        assert!(run(&mut slot, &mut store, 25, "").is_err());
        run(&mut slot, &mut store, 23, "").unwrap();
        let key = slot.as_ref().unwrap().review.as_ref().unwrap().0.clone();
        run(&mut slot, &mut store, 29, "oui;Titre;Lieu;lieu").unwrap();
        assert!(run(&mut slot, &mut store, 25, &key).is_err());
        run(&mut slot, &mut store, 23, "").unwrap();
        let key = slot.as_ref().unwrap().review.as_ref().unwrap().0.clone();
        store.save(Role::Tech, false).unwrap();
        assert!(run(&mut slot, &mut store, 25, &key).is_err());
        assert!(store.atlas().places.is_empty());
        run(&mut slot, &mut store, 26, "").unwrap();
        run(&mut slot, &mut store, 17, input).unwrap();
        run(&mut slot, &mut store, 23, "").unwrap();
        let key = slot.as_ref().unwrap().review.as_ref().unwrap().0.clone();
        assert!(
            Draft::run(
                &mut slot,
                Request {
                    store: &mut store,
                    action: 25,
                    text: &key,
                    page: Some(Page {
                        generation: 10,
                        columns: &[],
                        rows: &[]
                    }),
                    role: admin,
                    confirm: &|_| panic!()
                }
            )
            .is_err()
        );
        assert!(
            Draft::run(
                &mut slot,
                Request {
                    store: &mut store,
                    action: 25,
                    text: &key,
                    page: None,
                    role: admin,
                    confirm: &|_| Err("annulé")
                }
            )
            .is_err()
        );
        assert!(store.backups(admin()).unwrap().is_empty());
        run(&mut slot, &mut store, 25, &key).unwrap();
        assert!(run(&mut slot, &mut store, 25, &key).is_err());
        let saved = store.atlas().clone();
        assert_eq!(saved.places[0].name, "Lyon");
        let name = store.backups(admin()).unwrap().pop().unwrap();
        assert!(
            store
                .edit()
                .enter(&format!("{};Autre;;", saved.places[0].id))
                .is_err()
        );
        drop(store);
        let mut store = Store::open(&root, "fixture", admin()).unwrap();
        assert_eq!(store.atlas(), &saved);
        store.restore(admin(), &name).unwrap();
        assert!(!store.atlas().has_catalog());
        drop(store);
        let mut other = Store::open(&root, "other", admin()).unwrap();
        assert!(!run(&mut slot, &mut other, 15, "").unwrap().contains("Lyon"));
        drop(other);
        std::fs::remove_dir_all(root).unwrap()
    }
    #[test]
    fn staged_csv_keep_links_tours_and_filter_active_page() {
        let root = std::env::temp_dir().join(format!("glpi-terrain-{}", team::guid().unwrap()));
        let mut store = Store::open(&root, "fixture", admin()).unwrap();
        let file = root.join("import.csv");
        let file = file.to_str().unwrap();
        let csv = "Type;Nom;VilleId;SiteId;Latitude;Longitude\nVille;Ville A;;;42;1\nSite;Site B;Ville A;;43;2\nBâtiment;Hall C;;Site B;;\nVille;Ville D;;;44;3";
        std::fs::write(file, csv).unwrap();
        let mut slot = None;
        run(&mut slot, &mut store, 19, file).unwrap();
        let key = slot.as_ref().unwrap().import.as_ref().unwrap().0.clone();
        assert!(
            run(&mut slot, &mut store, 20, "1")
                .unwrap()
                .contains("4 ajouts")
        );
        assert!(run(&mut slot, &mut store, 20, "2").is_err());
        assert!(run(&mut slot, &mut store, 21, "périmé").is_err());
        assert!(slot.as_ref().unwrap().book.empty());
        std::fs::write(file, "Nom\nAutre").unwrap();
        run(&mut slot, &mut store, 21, &key).unwrap();
        assert!(run(&mut slot, &mut store, 21, &key).is_err());
        assert!(run(&mut slot, &mut store, 27, file).is_err());
        let d = slot.as_ref().unwrap();
        let city = label(&d.book.0[0]);
        let site = label(&d.book.0[2]);
        assert!(d.remove(&city).is_err());
        assert!(d.remove(&site).is_err());
        assert!(d.remove(&label(&d.book.0[3])).is_ok());
        let cols = ["ID", "Titre", "Lieu"].map(String::from);
        let rows = [
            ["42", "Panne Hall C", ""],
            ["43", "Ville A et Ville D", ""],
            ["44", "Réseau", "Ville D"],
        ]
        .map(|r| r.map(String::from).to_vec());
        let source = || Page {
            generation: 12,
            columns: &cols,
            rows: &rows,
        };
        let mut config = d.book.clone();
        config.1.location = "Lieu".into();
        let atlas = config.project(&d.base).unwrap();
        let (found, list) = atlas.review(source(), false, "matched;;1").unwrap();
        assert_eq!(found.len(), 2);
        assert!(
            list.contains("Hall C")
                && list.contains("Réseau")
                && !list.contains("Ville A et Ville D")
        );
        assert!(
            atlas
                .review(source(), true, "1")
                .unwrap()
                .1
                .contains("ID • 42")
        );
        assert!(
            atlas
                .review(source(), false, "ambiguous;43")
                .unwrap()
                .1
                .contains("Ville A et Ville D")
        );
        assert!(atlas.review(source(), false, "manual").is_err());
        assert!(atlas.review(source(), true, "0").is_err());
        assert!(
            config.diff(&d.base.catalog, Some(&source()), "").unwrap()[0].contains("3 attribution")
        );
        let mut route = atlas.clone();
        route.tour.push(site.clone());
        assert!(Catalog::default().project(&route).is_err());
        assert_eq!(
            serde_json::from_str::<Atlas>(r#"{"places":[],"tour":[]}"#).unwrap(),
            Atlas::default()
        );
        drop(store);
        std::fs::remove_dir_all(root).unwrap();
    }
}
