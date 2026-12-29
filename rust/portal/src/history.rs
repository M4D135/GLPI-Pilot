//! Volatile archive of verified fields and optional assignments. Never persist a
//! conversation or retrieve one again to display a past observation.
#[cfg(windows)]
pub mod matching;
use crate::{
    analytics::{INVALID, Result, STALE},
    conversations::Entry,
    signals::{METRICS, Sample, status},
};
use serde::Serialize;
use std::collections::{BTreeMap, HashSet};
use std::fmt::Write;
const HEADERS: [&str; 4] = ["ID", "Titre", "Statut", "Date d'ouverture"];
const LIMIT: usize = 64 * 1024 * 1024;
const ABSENT: &str = "Absent du relevé";
const NOTE: &str =
    "Une absence ne prouve pas une clôture. Les transitions sont constatées entre deux relevés.";
type Row = [String; 4];
struct Snapshot {
    sequence: u64,
    time: u64,
    date: String,
    rows: Vec<Row>,
    owners: Vec<[String; 2]>,
    context: Vec<[String; 2]>,
    protected: bool,
    size: usize,
}
impl Snapshot {
    fn sample(&self) -> Sample {
        Sample::new(
            self.sequence,
            true,
            true,
            self.rows.iter().map(|r| (number(r), r[2].as_str())),
        )
    }
    fn summary(&self) -> String {
        format!(
            "{} • {} • {} tickets{}",
            self.sequence,
            self.date,
            self.rows.len(),
            if self.protected { " • épinglé" } else { "" }
        )
    }
    fn export(&self) -> Result<Vec<u8>> {
        let mut data = String::from("\u{feff}");
        csv_row(&mut data, &HEADERS)?;
        for r in &self.rows {
            csv_row(&mut data, &r.each_ref().map(String::as_str))?;
        }
        Ok(data.into_bytes())
    }
}
pub(crate) fn csv_row(data: &mut String, cells: &[&str]) -> Result<()> {
    static FORMULA: std::sync::LazyLock<regex::Regex> =
        std::sync::LazyLock::new(|| regex::Regex::new(r"^[\s\p{Cc}\p{Cf}]*[=+@-]").unwrap());
    for (i, s) in cells.iter().enumerate() {
        if i > 0 {
            data.push(';')
        }
        data.push('"');
        if s.starts_with(['\t', '\r', '\n']) || FORMULA.is_match(s) {
            data.push('\'');
        }
        data.push_str(&s.replace('"', "\"\""));
        data.push('"');
    }
    data.push_str("\r\n");
    if data.len() > 16 * 1024 * 1024 {
        return Err("Export limité à 16 Mio.");
    }
    Ok(())
}
fn number(row: &Row) -> u64 {
    row[0].parse().unwrap_or_default()
}
#[derive(Default, Serialize)]
#[serde(rename_all = "PascalCase")]
struct Stock {
    before: i64,
    entered: i64,
    resolved: i64,
    reopened: i64,
    left_scope: i64,
    after: i64,
    unknown: i64,
    unexplained: i64,
}
#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Change<'a> {
    kind: &'static str,
    ticket_id: &'a str,
    field: &'static str,
    before: &'a str,
    after: &'a str,
    previous_row: Option<usize>,
    current_row: Option<usize>,
}
#[derive(Default)]
struct Diff<'a> {
    added: usize,
    absent: usize,
    changed: usize,
    unchanged: usize,
    stock: Option<Stock>,
    changes: Vec<Change<'a>>,
    truncated: bool,
}
impl<'a> Diff<'a> {
    fn record(&mut self, c: Change<'a>) {
        if self.changes.len() < 100_000 {
            self.changes.push(c)
        } else {
            self.truncated = true
        }
    }
    fn summary(&self) -> String {
        let mut out = format!(
            "{} apparus · {} absents du relevé · {} modifiés · {} inchangés",
            self.added, self.absent, self.changed, self.unchanged
        );
        if let Some(s) = &self.stock {
            let _ = write!(
                out,
                "\r\nActifs {} → {} • entrés {} • résolus {} • rouverts {} • sortis {} • statuts inconnus {} • écart inexpliqué {}",
                s.before,
                s.after,
                s.entered,
                s.resolved,
                s.reopened,
                s.left_scope,
                s.unknown,
                s.unexplained
            );
        }
        if self.truncated {
            out.push_str("\r\nAffichage limité aux 100 000 premiers changements de cellule.")
        }
        out
    }
}
#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Transfer<'a> {
    dimension: &'static str,
    before: &'a str,
    after: &'a str,
    count: usize,
    tickets: Vec<&'a str>,
}
fn transfers<'a>(before: &'a Snapshot, after: &'a Snapshot) -> Result<Vec<Transfer<'a>>> {
    if before.time >= after.time || before.sequence >= after.sequence {
        return Err("Ordre des relevés incorrect.");
    }
    let mut flows = BTreeMap::new();
    let mut result: Vec<Transfer<'_>> = Vec::new();
    for (i, row) in after.rows.iter().enumerate() {
        let Ok(j) = before.rows.binary_search_by_key(&number(row), number) else {
            continue;
        };
        for (k, dimension) in ["Techniciens", "Groupes"].into_iter().enumerate() {
            let a = before.owners[j][k].as_str();
            let b = after.owners[i][k].as_str();
            if a == b {
                continue;
            }
            fn label(s: &str) -> &str {
                if s.is_empty() { "Non renseigné" } else { s }
            }
            let key = (dimension, label(a), label(b));
            let pos = *flows.entry(key).or_insert_with(|| {
                result.push(Transfer {
                    dimension,
                    before: key.1,
                    after: key.2,
                    count: 0,
                    tickets: Vec::new(),
                });
                result.len() - 1
            });
            result[pos].tickets.push(row[0].as_str());
            result[pos].count += 1;
        }
    }
    for flow in &mut result {
        flow.tickets.sort_unstable()
    }
    result.sort_by(|a, b| b.count.cmp(&a.count).then(a.before.cmp(b.before)));
    Ok(result)
}
fn compare<'a>(before: &'a Snapshot, after: &'a Snapshot) -> Result<Diff<'a>> {
    if before.sequence >= after.sequence || before.time >= after.time {
        return Err("Choisissez deux relevés distincts dans l’ordre chronologique.");
    }
    let index = |snap: &Snapshot| -> Result<BTreeMap<u64, usize>> {
        let rows: BTreeMap<_, _> = snap
            .rows
            .iter()
            .enumerate()
            .map(|(i, r)| (number(r), i))
            .collect();
        if rows.len() != snap.rows.len() || rows.contains_key(&0) {
            return Err(INVALID);
        }
        Ok(rows)
    };
    let old = index(before)?;
    let new = index(after)?;
    let mut diff = Diff::default();
    let mut s = Stock::default();
    let active = |code| matches!(code, 1..=4);
    for (i, row) in after.rows.iter().enumerate() {
        let code = status(&row[2]);
        s.after += i64::from(active(code));
        s.unknown += i64::from(code == 0);
        let Some(&j) = old.get(&number(row)) else {
            diff.added += 1;
            s.entered += i64::from(active(code));
            diff.record(Change {
                kind: "Apparu",
                ticket_id: &row[0],
                field: "Présence",
                before: "Absent du relevé précédent",
                after: "Présent",
                previous_row: None,
                current_row: Some(i),
            });
            continue;
        };
        let prior = &before.rows[j];
        let last = status(&prior[2]);
        s.resolved += i64::from(active(last) && code >= 5);
        s.reopened += i64::from(last >= 5 && active(code));
        if prior == row && before.owners[j] == after.owners[i] {
            diff.unchanged += 1;
            continue;
        }
        diff.changed += 1;
        for (k, field) in ["Techniciens", "Groupes"].into_iter().enumerate() {
            if before.owners[j][k] != after.owners[i][k] {
                diff.record(Change {
                    kind: "Modifié",
                    ticket_id: &row[0],
                    field,
                    before: &before.owners[j][k],
                    after: &after.owners[i][k],
                    previous_row: Some(j),
                    current_row: Some(i),
                });
            }
        }
        for (c, &field) in HEADERS.iter().enumerate() {
            if prior[c] != row[c] {
                diff.record(Change {
                    kind: "Modifié",
                    ticket_id: &row[0],
                    field,
                    before: &prior[c],
                    after: &row[c],
                    previous_row: Some(j),
                    current_row: Some(i),
                })
            }
        }
    }
    for (j, row) in before.rows.iter().enumerate() {
        let code = status(&row[2]);
        s.before += i64::from(active(code));
        s.unknown += i64::from(code == 0);
        if !new.contains_key(&number(row)) {
            diff.absent += 1;
            s.left_scope += i64::from(active(code));
            diff.record(Change {
                kind: ABSENT,
                ticket_id: &row[0],
                field: "Présence",
                before: "Présent",
                after: "Statut inconnu hors du relevé",
                previous_row: Some(j),
                current_row: None,
            });
        }
    }
    s.unexplained = s.after - (s.before + s.entered - s.resolved + s.reopened - s.left_scope);
    if s.unknown < (before.rows.len() + after.rows.len()) as i64 {
        diff.stock = Some(s)
    }
    Ok(diff)
}
#[derive(Default)]
pub struct History {
    key: String,
    records: Vec<Snapshot>,
}
impl History {
    pub fn ensure(&self, key: &str) -> Result<()> {
        if self.records.is_empty() || self.key == key {
            Ok(())
        } else {
            Err(STALE)
        }
    }
    #[cfg(windows)]
    pub fn capture_run(
        &mut self,
        key: &str,
        sequence: u64,
        time: u64,
        date: &str,
        run: &crate::harvest::Run,
    ) -> Result<String> {
        if run.step() != crate::harvest::Step::Done {
            return Err(INVALID);
        }
        let mut context = Vec::new();
        for index in 0..run.entries().len() {
            let (category, _, asset) = run.match_fields(index)?;
            context.push([category.to_owned(), asset.to_owned()]);
        }
        self.store(
            key,
            sequence,
            time,
            date,
            (run.entries(), run.owners()),
            context,
        )
    }
    #[cfg(test)]
    pub fn capture(
        &mut self,
        key: &str,
        sequence: u64,
        time: u64,
        date: &str,
        entries: &[Entry],
        owners: &[[String; 2]],
    ) -> Result<String> {
        self.store(
            key,
            sequence,
            time,
            date,
            (entries, owners),
            vec![Default::default(); entries.len()],
        )
    }
    fn store(
        &mut self,
        key: &str,
        sequence: u64,
        time: u64,
        date: &str,
        data: (&[Entry], &[[String; 2]]),
        context: Vec<[String; 2]>,
    ) -> Result<String> {
        let (entries, owners) = data;
        if owners.len() != entries.len() || context.len() != entries.len() {
            return Err(INVALID);
        }
        self.ensure(key)?;
        if self
            .records
            .last()
            .is_some_and(|r| r.sequence >= sequence || r.time >= time)
        {
            return Err("Relevé déjà archivé ou horloge incohérente.");
        }
        let size = std::mem::size_of_val(owners)
            + std::mem::size_of_val(context.as_slice())
            + context.iter().flatten().map(String::len).sum::<usize>()
            + owners.iter().flatten().map(String::len).sum::<usize>()
            + entries
                .iter()
                .map(|e| {
                    std::mem::size_of::<Row>()
                        + 20
                        + e.title.len()
                        + e.status.len()
                        + e.opened.len()
                })
                .sum::<usize>();
        if size > LIMIT {
            return Err("Relevé trop volumineux pour cet historique.");
        }
        let mut total = self.records.iter().map(|r| r.size).sum::<usize>() + size;
        let mut remove = HashSet::new();
        for r in &self.records {
            if total <= LIMIT && self.records.len() - remove.len() < 120 {
                break;
            }
            if !r.protected {
                remove.insert(r.sequence);
                total -= r.size;
            }
        }
        if total > LIMIT || self.records.len() - remove.len() >= 120 {
            return Err("Historique plein. Désépinglez un relevé avant d’en ajouter un autre.");
        }
        let rows = entries
            .iter()
            .map(|e| {
                [
                    e.id.to_string(),
                    e.title.clone(),
                    e.status.clone(),
                    e.opened.clone(),
                ]
            })
            .collect();
        let snap = Snapshot {
            owners: owners.to_vec(),
            context,
            sequence,
            time,
            date: date.into(),
            rows,
            protected: false,
            size,
        };
        let result = format!(
            "Relevé archivé en mémoire • {} • {} anciens relevés non épinglés écartés.",
            snap.summary(),
            remove.len()
        );
        self.records.retain(|r| !remove.contains(&r.sequence));
        self.key = key.into();
        self.records.push(snap);
        Ok(result)
    }
    fn get(&self, seq: u64) -> Result<&Snapshot> {
        self.records
            .iter()
            .find(|r| r.sequence == seq)
            .ok_or("Relevé absent de cette session.")
    }
    pub fn flows(&self, op: usize, input: &str, current: &[Entry]) -> Result<String> {
        let fields = input
            .split(';')
            .map(|s| s.trim().parse::<usize>().map_err(|_| INVALID))
            .collect::<Result<Vec<_>>>()?;
        let [a, b, rest @ ..] = fields.as_slice() else {
            return Err(INVALID);
        };
        let flows = transfers(self.get(*a as u64)?, self.get(*b as u64)?)?;
        let mut out = String::new();
        if op == 54 {
            let _ = writeln!(
                out,
                "{} transferts distincts • comparaison par paire",
                flows.len()
            );
            for (i, f) in flows
                .iter()
                .enumerate()
                .skip(rest.first().copied().unwrap_or(0))
                .take(50)
            {
                let _ = writeln!(
                    out,
                    "{} • {} • {} → {} • {} tickets",
                    i + 1,
                    f.dimension,
                    f.before,
                    f.after,
                    f.count
                );
            }
        } else {
            let idx = rest.first().and_then(|i| i.checked_sub(1)).ok_or(INVALID)?;
            let flow = flows.get(idx).ok_or("Flux absent.")?;
            let wanted: HashSet<_> = flow
                .tickets
                .iter()
                .filter_map(|s| s.parse::<u64>().ok())
                .collect();
            let rows: Vec<_> = current.iter().filter(|e| wanted.contains(&e.id)).collect();
            let _ = writeln!(
                out,
                "{} tickets encore présents sur {}",
                rows.len(),
                wanted.len()
            );
            for e in rows.iter().skip(rest.get(1).copied().unwrap_or(0)).take(50) {
                let _ = writeln!(out, "#{} • {} • {}", e.id, e.title, e.status);
            }
        }
        Ok(out.replace('\n', "\r\n"))
    }
    pub fn csv(&self, seq: u64) -> Result<Vec<u8>> {
        self.get(seq)?.export()
    }
    pub fn command(&mut self, op: usize, input: &str) -> Result<String> {
        let fields: Vec<_> = input.split(';').map(str::trim).collect();
        let part = |i: usize| fields.get(i).copied().unwrap_or("");
        let seq = |i| {
            part(i)
                .parse::<u64>()
                .map_err(|_| "Numéro de relevé ou ticket attendu.")
        };
        let offset = |i| {
            if part(i).is_empty() {
                Ok(0)
            } else {
                part(i).parse::<usize>().map_err(|_| INVALID)
            }
        };
        let mut out = String::new();
        match op {
            43 => {
                let _ = writeln!(
                    out,
                    "{} relevés en mémoire. Effacer ou se déconnecter les supprime, même épinglés.",
                    self.records.len()
                );
                for r in self.records.iter().rev() {
                    let _ = writeln!(out, "{}", r.summary());
                }
            }
            44 | 52 => {
                let r = self.get(seq(0)?)?;
                let key = if op == 44 { "total" } else { part(1) };
                let sample = r.sample();
                let ids = sample.cohort(key)?;
                let _ = writeln!(out, "{} • {key} • {}", r.summary(), ids.len());
                for &i in ids
                    .iter()
                    .skip(offset(if op == 44 { 1 } else { 2 })?)
                    .take(50)
                {
                    let row = &r.rows[i];
                    let _ = writeln!(out, "#{} • {} • {} • {}", row[0], row[1], row[2], row[3]);
                }
            }
            45 => {
                let id = seq(0)?;
                let r = self
                    .records
                    .iter_mut()
                    .find(|r| r.sequence == id)
                    .ok_or(INVALID)?;
                r.protected = match part(1) {
                    "oui" => true,
                    "non" => false,
                    _ => return Err(INVALID),
                };
                out = r.summary();
            }
            46..=48 => {
                let d = compare(self.get(seq(0)?)?, self.get(seq(1)?)?)?;
                let _ = writeln!(out, "{}\n{NOTE}", d.summary());
                if op != 46 {
                    for c in d
                        .changes
                        .iter()
                        .filter(|c| op != 48 || c.kind == ABSENT)
                        .skip(offset(2)?)
                        .take(50)
                    {
                        let _ = writeln!(
                            out,
                            "#{} • {} • {} • {} → {}",
                            c.ticket_id, c.kind, c.field, c.before, c.after
                        );
                    }
                }
            }
            49 => {
                let id = seq(0)?;
                for r in &self.records {
                    if let Ok(i) = r.rows.binary_search_by_key(&id, number) {
                        let row = &r.rows[i];
                        let _ =
                            writeln!(out, "{} • #{} • {} • {}", r.summary(), id, row[1], row[2]);
                    }
                }
                if out.is_empty() {
                    return Err("Ticket non observé dans les relevés de cette session.");
                }
            }
            50 | 51 => {
                let end = if part(0).is_empty() {
                    self.records.len()
                } else {
                    let n = seq(0)?;
                    self.records
                        .iter()
                        .position(|r| r.sequence == n)
                        .ok_or(INVALID)?
                        + 1
                };
                let n = if part(1).is_empty() { 30 } else { offset(1)? };
                if !(1..=120).contains(&n) || end == 0 {
                    return Err("Choisissez entre 1 et 120 relevés existants.");
                }
                let selected = &self.records[end.saturating_sub(n)..end];
                let _ = writeln!(
                    out,
                    "{} relevés • {} paires chronologiques\n{NOTE}",
                    selected.len(),
                    selected.len() - 1
                );
                for (i, r) in selected.iter().enumerate().skip(offset(2)?).take(20) {
                    let _ = writeln!(out, "{}", r.summary());
                    if op == 51 {
                        if i > 0 {
                            let _ = writeln!(out, "{}", compare(&selected[i - 1], r)?.summary());
                        }
                    } else {
                        let sample = r.sample();
                        for (k, name) in &METRICS[..8] {
                            let value = sample
                                .cohort(k)
                                .map(|ids| ids.len().to_string())
                                .unwrap_or_else(|_| "indisponible".into());
                            let _ = write!(out, "{name} • {value}   ");
                        }
                        out.push('\n');
                    }
                }
            }
            _ => return Err(INVALID),
        }
        Ok(out.replace("\r\n", "\n").replace('\n', "\r\n"))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use base64::{Engine, engine::general_purpose::STANDARD};
    use serde_json::{Value, json};
    #[test]
    fn capture_keeps_category_and_asset_with_the_ticket() {
        let mut history = History::default();
        let entries = [Entry::new(1, "Imprimante", "2025-01-01", "Nouveau").unwrap()];
        let context = vec![["Bureau".to_owned(), "Laser".to_owned()]];
        let owners = [Default::default()];
        let rows = (entries.as_slice(), owners.as_slice());
        assert!(history.store("source", 1, 1, "jour", rows, vec![]).is_err());
        history
            .store("source", 1, 1, "jour", rows, context.clone())
            .unwrap();
        assert_eq!(history.records[0].context, context);
    }
    #[test]
    fn reference_631_stock_changes_and_csv() {
        let f: Value = serde_json::from_str(include_str!("../../parity/analytics.json")).unwrap();
        let data = &f["history"];
        let mut h = History::default();
        for (i, key) in ["first", "last"].iter().enumerate() {
            let rows: Vec<Row> = serde_json::from_value(data[key].clone()).unwrap();
            let entries: Vec<_> = rows
                .iter()
                .map(|r| Entry::new(number(r), &r[1], &r[3], &r[2]).unwrap())
                .collect();
            h.capture(
                "source",
                i as u64 + 1,
                i as u64 + 1,
                key,
                &entries,
                &vec![Default::default(); entries.len()],
            )
            .unwrap();
        }
        let (a, b) = (h.get(1).unwrap(), h.get(2).unwrap());
        assert_eq!(compare(b, a).is_ok(), data["badOrder"]);
        let diff = compare(a, b).unwrap();
        assert_eq!(diff.added, data["Added"]);
        assert_eq!(diff.absent, data["Absent"]);
        assert_eq!(diff.changed, data["Changed"]);
        assert_eq!(diff.unchanged, data["Unchanged"]);
        assert_eq!(json!(diff.stock), data["ActiveStock"]);
        assert_eq!(json!(diff.changes), data["Changes"]);
        assert_eq!(STANDARD.encode(h.csv(2).unwrap()), data["csv"]);
        assert!(h.command(48, "1;2").unwrap().contains("#3"));
        assert!(h.command(49, "1").unwrap().contains("Écran bleu"));
        assert!(h.command(51, "2;2").unwrap().contains("rouverts 1"));
        assert!(h.command(52, "2;active").unwrap().contains("#8"));
        assert!(h.command(47, "2;1").is_err());
    }
    #[test]
    fn reference_631_transfers() {
        let f: Value = serde_json::from_str(include_str!("../../parity/analytics.json")).unwrap();
        let mut h = History::default();
        for (i, key) in ["start", "end"].iter().enumerate() {
            let rows: Vec<[String; 6]> =
                serde_json::from_value(f["transfers"][key].clone()).unwrap();
            let entries: Vec<_> = rows
                .iter()
                .map(|r| Entry::new(r[0].parse().unwrap(), &r[1], &r[3], &r[2]).unwrap())
                .collect();
            let owners: Vec<_> = rows.iter().map(|r| [r[4].clone(), r[5].clone()]).collect();
            h.capture("source", i as u64 + 1, i as u64 + 1, key, &entries, &owners)
                .unwrap();
        }
        assert_eq!(
            json!(transfers(h.get(1).unwrap(), h.get(2).unwrap()).unwrap()),
            f["transfers"]["Transfers"]
        );
        let current = [
            Entry::new(1, "Restant", "", "").unwrap(),
            Entry::new(3, "Autre", "", "").unwrap(),
        ];
        let page = h.flows(55, "1;2;1", &current).unwrap();
        assert!(page.contains("#1") && !page.contains("#3"));
        assert!(h.flows(54, "2;1", &current).is_err());
    }
    #[test]
    fn pins_isolation_and_csv_guard() {
        let mut h = History::default();
        let entries = [Entry::new(1, "\u{200b}=1+2", "", "Inclassable").unwrap()];
        for seq in 1..=120 {
            h.capture("a", seq, seq, "test", &entries, &[Default::default()])
                .unwrap();
            h.command(45, &format!("{seq};oui")).unwrap();
        }
        assert!(
            h.capture("a", 121, 121, "test", &entries, &[Default::default()])
                .is_err()
        );
        assert!(
            h.capture("b", 121, 121, "test", &entries, &[Default::default()])
                .is_err()
        );
        assert!(
            compare(h.get(1).unwrap(), h.get(2).unwrap())
                .unwrap()
                .stock
                .is_none()
        );
        assert!(
            String::from_utf8(h.csv(1).unwrap())
                .unwrap()
                .contains("'\u{200b}=")
        );
        h.command(45, "2;non").unwrap();
        h.capture("a", 121, 121, "test", &entries, &[Default::default()])
            .unwrap();
        assert!(h.get(2).is_err());
        assert!(h.get(1).is_ok());
    }
}
