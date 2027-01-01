//! Compare only trusted snapshots of a compatible schema. The change index
//! contains row/column coordinates so that long cells are not copied twice.
use super::*;
use demo::correspondance::State as Mapping;
use std::collections::HashSet;
mod insights;
#[cfg(test)]
mod tests;

const GONE: &str = "Comparaison expirée. Relancez-la.";
const INVALID: &str = "Identifiant de relevé invalide.";
const MISSING_RECEIPT: &str = "Le relevé historique n’est plus disponible.";
const ABSENT: &str = "Absent du relevé";
const MAX_CHANGES: usize = 100_000;

#[derive(Clone)]
pub(super) struct Grid {
    pub(super) meta: Value,
    pub(super) data: std::sync::Arc<Payload>,
    pub(super) map: Mapping,
    pub(super) cols: BTreeMap<&'static str, usize>,
}
impl Grid {
    pub(super) fn fetch(book: &Book<'_>, id: &str) -> Local<Self> {
        if !team::identifier(id) || id.bytes().all(|c| c == b'0') {
            return Err(INVALID);
        }
        let meta = book.list().find(|r| r["id"] == id).ok_or(MISSING_RECEIPT)?;
        let data = book.read(meta)?;
        let map = Mapping::restored(&data.mapping)?;
        let cols = map.indices(&data.headers);
        Ok(Self {
            meta: meta.clone(),
            data: data.into(),
            map,
            cols,
        })
    }
    fn value(&self, row: usize, col: usize) -> &str {
        self.data
            .rows
            .get(row)
            .and_then(|r| r.get(col))
            .map_or("", String::as_str)
    }
    fn status(&self, row: usize) -> u8 {
        self.cols.get("status").map_or(0, |&c| {
            crate::signals::status(self.map.normalize("status", self.value(row, c)))
        })
    }
    fn order(&self) -> Option<Vec<(String, usize)>> {
        let mut rows: Vec<_> = ids(&self.data.rows, &self.cols)?.into_iter().collect();
        rows.sort_unstable_by_key(|r| r.1);
        Some(rows)
    }
}
fn column_notices(before: &Grid, after: &Grid) -> Vec<String> {
    let new = after.map.bindings(&after.data.headers);
    let mut notes = Vec::new();
    for b in before.map.bindings(&before.data.headers) {
        let Some(a) = new.iter().find(|n| n.key == b.key) else {
            continue;
        };
        let effect = match b.key {
            "resolved" => "délais et calendrier des résolutions",
            "created" => "âge, ancienneté et délais",
            "due" => "échéances et retards",
            "status" => "stock actif et transitions",
            "group" | "assignee" => "répartitions et réaffectations",
            "id" => "comparaison des tickets et rapprochements",
            _ => "filtres et requêtes sur ce champ",
        };
        if a.state == "ambiguous" && b.state != "ambiguous" {
            notes.push(format!(
                "{} · plusieurs colonnes possibles. À vérifier pour les {effect}.",
                b.label
            ));
        } else if b.index.is_some() && a.index.is_none() {
            notes.push(format!("« {} » manquante · {effect} à vérifier.", b.header));
        } else if b.index.is_some() && a.index.is_some() && a.header != b.header {
            notes.push(format!(
                "{} · nouveau libellé ou correspondance « {} » → « {} » · {effect}.",
                b.label, b.header, a.header
            ));
        }
    }
    notes
}
fn different<'a>(one: &'a [String], other: &[String]) -> Vec<&'a str> {
    let mut present: HashSet<_> = other.iter().map(String::as_str).collect();
    one.iter()
        .map(String::as_str)
        .filter(|s| present.insert(*s))
        .collect()
}
struct Change {
    kind: &'static str,
    ticket: String,
    column: Option<usize>,
    old: Option<usize>,
    new: Option<usize>,
}
#[derive(Default)]
struct Stock {
    initial: i64,
    entered: i64,
    resolved: i64,
    reopened: i64,
    left: i64,
    end: i64,
    unknown: i64,
}
impl Stock {
    fn view(&self) -> Value {
        json!({"before":self.initial,"entered":self.entered,"resolved":self.resolved,"reopened":self.reopened,
            "leftScope":self.left,"after":self.end,"unknown":self.unknown,
            "unexplained":self.end-(self.initial+self.entered-self.resolved+self.reopened-self.left)})
    }
}
fn display(n: usize) -> String {
    let mut digits = n.to_string();
    for i in (0..digits.len())
        .rev()
        .skip(2)
        .step_by(3)
        .filter(|&i| i != 0)
    {
        digits.insert(i, '\u{202f}');
    }
    digits
}
struct Comparison {
    id: String,
    before: Grid,
    after: Grid,
    compatible: bool,
    truncated: bool,
    changes: Vec<Change>,
}
impl Comparison {
    fn push(
        &mut self,
        kind: &'static str,
        id: &str,
        column: Option<usize>,
        old: Option<usize>,
        new: Option<usize>,
    ) {
        if self.changes.len() >= MAX_CHANGES {
            self.truncated = true;
            return;
        }
        self.changes.push(Change {
            kind,
            ticket: id.to_owned(),
            column,
            old,
            new,
        })
    }
    fn compare(&mut self) -> Value {
        let before = &self.before.meta;
        let after = &self.after.meta;
        let mut warnings = Vec::new();
        if before["sourceKey"].as_str().is_none_or(str::is_empty)
            || before["sourceKey"] != after["sourceKey"]
        {
            warnings.push(
                "Les sources ou leurs critères diffèrent, ou leur provenance n’est pas confirmée.",
            );
        }
        if before["complete"] != true || after["complete"] != true {
            warnings.push("Les deux relevés doivent avoir une extraction complète confirmée.");
        }
        if [before, after]
            .iter()
            .any(|m| m["searchVerified"] != true || m["scopeVerified"] != true)
        {
            warnings.push("Les critères de recherche n’ont pas été observés : mémorisez une URL contenant les filtres ou affichez les contrôles de recherche GLPI.");
        }
        if before["rulesFingerprint"] != after["rulesFingerprint"] {
            warnings.push("Les règles de correspondance, de date ou de localisation ont changé.")
        }
        if before["schemaFingerprint"] != after["schemaFingerprint"] {
            warnings.push("La structure des colonnes a changé. Les différences de schéma sont affichées séparément.")
        }
        let old = self.before.order();
        let new = self.after.order();
        if old.is_none() || new.is_none() {
            warnings.push(
                "Les identifiants doivent être présents, reconnus et uniques dans chaque relevé.",
            )
        }
        self.compatible = warnings.is_empty();
        let (mut added, mut absent, mut changed, mut unchanged, mut reassigned) = (0, 0, 0, 0, 0);
        let mut stock = Stock::default();
        let mut active = Value::Null;
        let summary = if self.compatible {
            let original = old.unwrap_or_default();
            let current = new.unwrap_or_default();
            let by_id: HashMap<_, _> = original.iter().map(|(id, i)| (id, *i)).collect();
            let mut found = vec![false; original.len()];
            let statuses = [&self.before, &self.after]
                .iter()
                .all(|g| g.cols.contains_key("status"));
            for (id, j) in &current {
                let b = if statuses { self.after.status(*j) } else { 0 };
                stock.end += i64::from((1..=4).contains(&b));
                stock.unknown += i64::from(b == 0);
                let Some(&i) = by_id.get(id) else {
                    stock.entered += i64::from((1..=4).contains(&b));
                    added += 1;
                    self.push("Apparu", id, None, None, Some(*j));
                    continue;
                };
                found[i] = true;
                let mut different = false;
                for col in 0..self.after.data.headers.len() {
                    if self.before.value(i, col) != self.after.value(*j, col) {
                        different = true;
                        self.push("Modifié", id, Some(col), Some(i), Some(*j));
                    }
                }
                if different {
                    changed += 1
                } else {
                    unchanged += 1
                }
                if statuses {
                    let a = self.before.status(i);
                    stock.initial += i64::from((1..=4).contains(&a));
                    stock.unknown += i64::from(a == 0);
                    stock.resolved += i64::from(matches!((a, b), (1..=4, 5 | 6)));
                    stock.reopened += i64::from(matches!((a, b), (5 | 6, 1..=4)));
                }
                if let (Some(&a), Some(&b)) = (
                    self.before.cols.get("assignee"),
                    self.after.cols.get("assignee"),
                ) && self.before.value(i, a) != self.after.value(*j, b)
                {
                    reassigned += 1
                }
            }
            for (id, i) in &original {
                if found[*i] {
                    continue;
                }
                if statuses {
                    let a = self.before.status(*i);
                    let left = i64::from((1..=4).contains(&a));
                    stock.left += left;
                    stock.initial += left;
                    stock.unknown += i64::from(a == 0)
                }
                absent += 1;
                self.push(ABSENT, id, None, Some(*i), None);
            }
            if statuses
                && (original.is_empty()
                    || current.is_empty()
                    || stock.unknown < (original.len() + current.len()) as i64)
            {
                active = stock.view()
            }
            if self.truncated {
                warnings.push("L’affichage des différences est limité à 100 000 cellules ; les compteurs portent sur toutes les lignes.")
            }
            warnings.push("Une absence ne prouve pas une clôture. Les transitions sont constatées entre les deux relevés, leur heure exacte est inconnue.");
            format!(
                "{} apparus · {} absents du relevé · {} modifiés · {} inchangés",
                display(added),
                display(absent),
                display(changed),
                display(unchanged)
            )
        } else {
            "Comparaison métier indisponible : les relevés ne sont pas comparables.".to_owned()
        };
        let left = &self.before.data.headers;
        let right = &self.after.data.headers;
        json!({"comparisonId":self.id,"compatible":self.compatible,"warnings":warnings,"addedColumns":different(right,left),
        "removedColumns":different(left,right),"added":added,"absent":absent,"changed":changed,"unchanged":unchanged,
        "activeStock":active,"resolutionsObserved":stock.resolved,"reopeningsObserved":stock.reopened,
        "reassignmentsObserved":reassigned,"truncated":self.truncated,"summary":summary,"count":self.changes.len(),
        "columnChanges":column_notices(&self.before,&self.after),"before":self.before.meta,"after":self.after.meta})
    }
}
fn clip(text: &str) -> String {
    let mut left = 4000;
    for (i, c) in text.char_indices() {
        if c.len_utf16() > left {
            return format!("{}…", &text[..i]);
        }
        left -= c.len_utf16()
    }
    text.to_owned()
}
impl Comparison {
    fn changes(&self, a: &Value) -> Local<Value> {
        let kind = field(a, "kind", 50, "Champ texte invalide : kind")?;
        let term = field(a, "search", 300, "Champ texte invalide : search")?.to_lowercase();
        let offset = size(a, "offset", 0, 0, i32::MAX as u64)? as usize;
        let limit = size(a, "limit", 100, 1, 200)? as usize;
        let mut kinds = Vec::new();
        let mut rows = Vec::new();
        let mut total = 0;
        for change in &self.changes {
            if !kinds.contains(&change.kind) {
                kinds.push(change.kind)
            }
            if !kind.is_empty() && change.kind != kind {
                continue;
            }
            let (field, before, after) = match (change.column, change.old, change.new) {
                (Some(col), Some(i), Some(j)) => (
                    self.after.data.headers[col].as_str(),
                    self.before.value(i, col),
                    self.after.value(j, col),
                ),
                (None, None, Some(_)) => ("Présence", "Absent du relevé précédent", "Présent"),
                (None, Some(_), None) => ("Présence", "Présent", "Statut inconnu hors du relevé"),
                _ => return Err(BROKEN),
            };
            if !term.is_empty()
                && ![change.ticket.as_str(), field, before, after, change.kind]
                    .iter()
                    .any(|s| s.to_lowercase().contains(&term))
            {
                continue;
            }
            if total >= offset && rows.len() < limit {
                rows.push(json!({"kind":change.kind,"ticketId":change.ticket,"field":field,"before":clip(before),"after":clip(after),"previousRow":change.old,"currentRow":change.new}));
            }
            total += 1
        }
        Ok(json!({"total":total,"offset":offset,"limit":limit,"kinds":kinds,"rows":rows}))
    }
    fn absent(&self, work: &Work<'_>, session: &Value) -> Local<Value> {
        let key = enrichment::source_key(session).unwrap_or_default();
        if !self.compatible || key.is_empty() || self.before.meta["sourceKey"] != key {
            return Err(
                "Chargez une recherche actuelle du même contexte confirmé pour préparer la vérification des absents.",
            );
        }
        let file = work.file.ok_or(SCOPE)?;
        let configured = work.settings["ticketDetails"]["idColumn"]
            .as_str()
            .unwrap_or_default();
        let mut columns = self
            .before
            .data
            .headers
            .iter()
            .enumerate()
            .filter(|(_, name)| {
                if !configured.is_empty() {
                    return name.as_str() == configured;
                }
                matches!(
                    name.split_whitespace()
                        .collect::<Vec<_>>()
                        .join(" ")
                        .to_ascii_lowercase()
                        .as_str(),
                    "id" | "identifiant" | "ticket id"
                )
            });
        let index = columns
            .next()
            .map(|(i, _)| i)
            .filter(|_| columns.next().is_none());
        let mut references = Vec::new();
        let mut total = 0;
        for entry in self.changes.iter().filter(|r| r.kind == ABSENT) {
            total += 1;
            if total > 1000 {
                continue;
            }
            let source = self.before.value(
                entry.old.ok_or(BROKEN)?,
                index.ok_or("Vérifiez la colonne d’identifiant du ticket.")?,
            );
            let id = adapters::reference::id(source)?;
            if id != entry.ticket {
                return Err(SCOPE);
            }
            let (_, url) = queue::address(file, work.settings, &id)?;
            references.push(json!({"id":id,"url":url}))
        }
        Ok(
            json!({"revision":work.revision,"sourceKey":key,"references":references,"total":total,
            "truncated":total>1000,"label":format!("Absents du relevé · {} références à vérifier séparément des archives",references.len())}),
        )
    }
}
#[derive(Default)]
pub(in crate::ui::original::records_cache::personal) struct Session {
    stored: Option<(i64, Box<Comparison>)>,
}
impl Session {
    pub(in crate::ui::original::records_cache::personal) fn request(
        &mut self,
        book: &Book<'_>,
        work: &Work<'_>,
        session: &Value,
        op: &str,
        a: &Value,
        generate: impl FnOnce() -> Local<String>,
    ) -> Local<Value> {
        if work.role == Role::User {
            return Err(DENIED);
        }
        let epoch = policy::generation();
        if op == "history.compare" {
            let assess = a["assess"] == true;
            if assess {
                self.stored = None;
            }
            let first = field(a, "beforeId", 96, "Champ texte invalide : beforeId")?;
            let second = field(a, "afterId", 96, "Champ texte invalide : afterId")?;
            if first == second {
                return Err("Choisissez deux relevés distincts dans l’ordre chronologique.");
            }
            let before = Grid::fetch(book, first)?;
            let after = Grid::fetch(book, second)?;
            if !assess && instant(&before.meta["capturedAt"]) >= instant(&after.meta["capturedAt"])
            {
                return Err("Le relevé précédent doit être antérieur au relevé suivant.");
            }
            let mut item = Box::new(Comparison {
                id: generate()?,
                before,
                after,
                changes: vec![],
                compatible: false,
                truncated: false,
            });
            let mut result = item.compare();
            if assess {
                result = insights::assessed(&item, result);
                if result["verified"] != true {
                    return Ok(result);
                }
            }
            self.stored = Some((epoch, item));
            return Ok(result);
        }
        if op == "history.absent.references" {
            if a["revision"] != work.revision {
                return Err("Le relevé a changé. Rechargez la vue avant de poursuivre.");
            }
            if !adapters::reference::can_write(work, session) {
                return Err(SCOPE);
            }
        }
        let (generation, cache) = self.stored.as_ref().ok_or(GONE)?;
        if *generation != epoch
            || cache.id != field(a, "comparisonId", 96, "Champ texte invalide : comparisonId")?
            || [&cache.before, &cache.after].iter().any(|g| {
                !book.list().any(|m| {
                    m["id"] == g.meta["id"]
                        && m["runId"] == g.meta["runId"]
                        && m["sourceKey"] == g.meta["sourceKey"]
                })
            })
        {
            return Err(GONE);
        }
        match op {
            "history.changes" if a["view"] == "tickets" => insights::explain(cache, a),
            "history.changes" => cache.changes(a),
            "history.absent.references" => cache.absent(work, session),
            _ => Err(BAD),
        }
    }
}

pub(super) fn compare_pair(before: &Grid, after: &Grid) -> Value {
    Comparison {
        id: String::new(),
        before: before.clone(),
        after: after.clone(),
        compatible: false,
        truncated: false,
        changes: Vec::new(),
    }
    .compare()
}
