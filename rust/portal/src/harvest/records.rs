//! Projection of the verified inventory. The original DOM is never saved.
//! The basket uses canonical ticket numbers, never page offsets.
use super::{Run, Step};
use crate::{
    analytics::{self, INVALID, Result, STALE},
    conversations::date,
    signals::status,
};
use glpi_pilot::{connector, ticket::Search};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    collections::{BTreeMap, BTreeSet, HashSet},
    fmt::Write,
};

const LABELS: [&str; 8] = [
    "ID",
    "Titre",
    "Date d'ouverture",
    "Dernière modification",
    "Attribué à - Groupe",
    "Attribué à - Technicien",
    "Statut",
    "Lieu",
];
const ALL: [usize; 8] = [0, 1, 2, 3, 4, 5, 6, 7];
const MISSING: &str = "Aucune vue de ce nom pour ces colonnes.";
const BAD: &str = "Numéro, champ, recherche ou vue de relevé invalide.";
pub fn help(op: usize) -> &'static str {
    match op {
        64 => {
            "Texte facultatif ; décalage facultatif. Recherche sur les huit champs disponibles. Pages de 50 lignes."
        }
        65 => "Numéro du ticket ; numéro de colonne de 1 à 8. Voir Colonnes pour les numéros.",
        66 => {
            "Colonnes numérotées à afficher, séparées par des virgules. Exemple • 1,2,7. Saisie vide pour consulter."
        }
        67 => {
            "Bilan des valeurs absentes, distinctes et non interprétées dans les huit champs du relevé."
        }
        68 => {
            "Numéros de tickets à ajouter au panier, séparés par des virgules. Saisie vide pour consulter. Pour vider, saisir vider."
        }
        69 => {
            "Saisir un décalage facultatif. Affiche les tickets du panier présents dans ce relevé."
        }
        70 => {
            "Nom de la vue ; texte recherché. Sauvegarde aussi le choix des colonnes. Même nom pour modifier."
        }
        71 => "Nom de la vue à ouvrir ; décalage facultatif. Laisser vide pour la liste des vues.",
        72 => "Nom de la vue à retirer de ce contexte.",
        73 => {
            "Laisser vide pour comparer la structure des colonnes. Saisir accepter pour en faire la nouvelle référence."
        }
        74 => {
            "Nouveau chemin absolu .csv ; recherche facultative. Fichier en clair limité aux colonnes choisies."
        }
        75 => "Nouveau chemin absolu .csv pour les tickets du panier présents dans le relevé.",
        _ => "Relevé de la collecte vérifiée.",
    }
}

fn fingerprint(headers: &[String]) -> String {
    let mut sha = Sha256::new();
    let mut push = |s: &str| {
        sha.update(format!("{}:", s.len()));
        sha.update(s.as_bytes())
    };
    push(&headers.len().to_string());
    for name in headers {
        push(name)
    }
    format!("{:X}", sha.finalize())
}
fn difference(a: &[String], b: &[String]) -> Vec<String> {
    let mut counts = BTreeMap::new();
    for h in b {
        *counts.entry(h.as_str()).or_insert(0usize) += 1;
    }
    a.iter()
        .filter(|h| {
            let count = counts.entry(h.as_str()).or_default();
            if *count == 0 {
                true
            } else {
                *count -= 1;
                false
            }
        })
        .cloned()
        .collect()
}
pub(crate) fn changes(prev: &[String], current: &[String]) -> (Vec<String>, Vec<String>, bool) {
    let added = difference(current, prev);
    let removed = difference(prev, current);
    let reordered = added.is_empty() && removed.is_empty() && prev != current;
    (added, removed, reordered)
}
fn columns(s: &str) -> Result<Vec<usize>> {
    let v = s
        .split(',')
        .map(|n| {
            n.trim()
                .parse::<usize>()
                .ok()
                .and_then(|i| i.checked_sub(1))
                .ok_or(BAD)
        })
        .collect::<Result<Vec<_>>>()?;
    validate_columns(&v)?;
    Ok(v)
}
fn validate_columns(v: &[usize]) -> Result<()> {
    let mut seen = HashSet::new();
    if v.is_empty() || v.iter().any(|&i| i >= 8 || !seen.insert(i)) {
        return Err(BAD);
    }
    Ok(())
}
fn valid(name: &str, q: &str) -> bool {
    analytics::text(name, 120)
        && q.encode_utf16().count() <= 2000
        && !q.chars().any(char::is_control)
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(deny_unknown_fields)]
struct View {
    schema: String,
    name: String,
    search: String,
    visible: Vec<usize>,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(deny_unknown_fields)]
pub struct Settings {
    pub key: String,
    pub revision: u64,
    reference: Vec<String>,
    visible: Vec<usize>,
    views: Vec<View>,
    basket: BTreeSet<u64>,
}
impl Settings {
    pub fn new(key: &str) -> Self {
        Self {
            key: key.into(),
            revision: 0,
            reference: vec![],
            visible: ALL.into(),
            views: vec![],
            basket: BTreeSet::new(),
        }
    }
    pub fn validate(&self, key: &str) -> Result<()> {
        if self.key != key
            || self.basket.contains(&0)
            || self.basket.len() > 10_000
            || self.views.len() > 64
            || self.reference.len() > 2048
            || self
                .reference
                .iter()
                .any(|h| h.encode_utf16().count() > 8192 || h.contains('\0'))
        {
            return Err(INVALID);
        }
        validate_columns(&self.visible)?;
        let mut names = HashSet::new();
        for v in &self.views {
            if !valid(&v.name, &v.search)
                || v.schema.len() != 64
                || !v.schema.bytes().all(|c| c.is_ascii_hexdigit())
                || !names.insert((&v.schema, v.name.to_lowercase()))
            {
                return Err(INVALID);
            }
            validate_columns(&v.visible)?;
        }
        analytics::bytes(self, 2 * 1024 * 1024)?;
        Ok(())
    }
    fn named(&self, key: &str, name: &str) -> Option<usize> {
        self.views
            .iter()
            .position(|v| v.schema == key && v.name.to_lowercase() == name.to_lowercase())
    }
    fn save_view(&mut self, key: String, name: &str, q: &str) -> Result<()> {
        if !valid(name, q) {
            return Err(BAD);
        }
        let old = self.named(&key, name);
        let view = View {
            schema: key,
            name: name.into(),
            search: q.into(),
            visible: self.visible.clone(),
        };
        if let Some(i) = old {
            self.views[i] = view
        } else if self.views.len() < 64 {
            self.views.push(view)
        } else {
            return Err("Maximum de 64 vues par contexte.");
        }
        Ok(())
    }
    fn add(&mut self, run: &Run, raw: &str) -> Result<usize> {
        let mut added = BTreeSet::new();
        for part in raw.split(',') {
            let id = connector::read_id(part).map_err(|_| BAD)?;
            run.position_of(id)?;
            if !self.basket.contains(&id) {
                added.insert(id);
            }
        }
        if added.len() + self.basket.len() > 10_000 {
            return Err("Panier limité à 10 000 tickets.");
        }
        let n = added.len();
        self.basket.extend(added);
        Ok(n)
    }
}
pub struct Plan {
    pub output: String,
    pub export: Option<(String, Vec<u8>)>,
}
impl Run {
    fn position_of(&self, id: u64) -> Result<usize> {
        self.entries
            .binary_search_by_key(&id, |e| e.id)
            .map_err(|_| "Ticket absent de la collecte courante.")
    }
    fn cells<'a>(&'a self, i: usize, id: &'a str) -> [&'a str; 8] {
        let e = &self.entries[i];
        [
            id,
            &e.title,
            &e.opened,
            &self.modified[i],
            &self.owners[i][1],
            &self.owners[i][0],
            &e.status,
            &self.locations[i],
        ]
    }
    fn matching(&self, q: &str, basket: Option<&BTreeSet<u64>>) -> Result<Vec<usize>> {
        if q.encode_utf16().count() > 4000 {
            return Err(BAD);
        }
        let words = Search::new(q);
        Ok(self
            .entries
            .iter()
            .enumerate()
            .filter_map(|(i, e)| {
                if basket.is_some_and(|b| !b.contains(&e.id)) {
                    return None;
                }
                words.matches(self.cells(i, &e.id.to_string())).then_some(i)
            })
            .collect())
    }
    fn table(
        &self,
        q: &str,
        basket: Option<&BTreeSet<u64>>,
        visible: &[usize],
        offset: &str,
    ) -> Result<String> {
        let start = if offset.is_empty() {
            0
        } else {
            offset.parse().map_err(|_| BAD)?
        };
        if start > self.entries.len() {
            return Err(BAD);
        }
        let rows = self.matching(q, basket)?;
        let mut out = format!(
            "{} correspondances sur {} tickets • décalage {start}\r\n{}",
            rows.len(),
            self.entries.len(),
            visible
                .iter()
                .map(|&i| LABELS[i])
                .collect::<Vec<_>>()
                .join(" | ")
        );
        for &i in rows.iter().skip(start).take(50) {
            let id = self.entries[i].id.to_string();
            let cells = self.cells(i, &id);
            out.push_str("\r\n");
            for (p, &j) in visible.iter().enumerate() {
                if p > 0 {
                    out.push_str(" | ")
                }
                let s = cells[j];
                out.extend(
                    s.chars()
                        .take(500)
                        .map(|c| if c.is_control() { ' ' } else { c }),
                );
                if s.chars().nth(500).is_some() {
                    out.push('…')
                }
            }
        }
        Ok(out)
    }
    fn export_rows(&self, rows: &[usize], visible: &[usize]) -> Result<Vec<u8>> {
        let mut csv = String::from("\u{feff}");
        let mut line = |cells: [&str; 8]| {
            crate::history::csv_row(
                &mut csv,
                &visible.iter().map(|&i| cells[i]).collect::<Vec<_>>(),
            )
        };
        line(LABELS)?;
        for &i in rows {
            line(self.cells(i, &self.entries[i].id.to_string()))?
        }
        Ok(csv.into_bytes())
    }
    fn quality(&self) -> [[usize; 4]; 8] {
        let mut tally = [[0; 4]; 8];
        let mut values: [HashSet<&str>; 8] = Default::default();
        for i in 0..self.entries.len() {
            // Ticket IDs have already been checked for positivity and uniqueness.
            for (j, text) in self.cells(i, "ID").into_iter().enumerate() {
                let a = &mut tally[j];
                if text.trim().is_empty() {
                    a[1] += 1;
                    continue;
                }
                a[0] += 1;
                a[2] += usize::from(match j {
                    2 | 3 => date(text).is_none(),
                    6 => status(text) == 0,
                    _ => false,
                });
                if j == 0 {
                    a[3] = a[0].min(5000)
                } else if values[j].len() < 5000 {
                    values[j].insert(text);
                    a[3] = values[j].len()
                }
            }
        }
        tally
    }

    pub fn records(&self, p: &mut Settings, op: usize, input: &str) -> Result<Plan> {
        if self.step() != Step::Done {
            return Err(STALE);
        }
        let (a, b) = input
            .split_once(';')
            .map_or((input, ""), |(a, b)| (a.trim(), b.trim()));
        if !matches!(op, 64 | 65 | 70 | 71 | 74) && input.contains(';') {
            return Err(BAD);
        }
        let key = fingerprint(&self.columns);
        let mut export = None;
        let output = match op {
            64 => self.table(a, None, &p.visible, b)?,
            65 => {
                let id = connector::read_id(a).map_err(|_| BAD)?;
                let i = self.position_of(id)?;
                let j = columns(b)?;
                let &[j] = j.as_slice() else { return Err(BAD) };
                let n = id.to_string();
                let raw = self.cells(i, &n)[j];
                let interpretation = if raw.is_empty() {
                    "Valeur absente".to_owned()
                } else {
                    match j {
                        2 | 3 => date(raw).map_or_else(
                            || "Date non interprétée".to_owned(),
                            |d| format!("Date • {d}"),
                        ),
                        6 => format!("Statut GLPI • {}", status(raw)),
                        0 => format!("Ticket #{n}"),
                        _ => "Texte".into(),
                    }
                };
                format!("#{} • {} • {interpretation}\r\n{}", id, LABELS[j], raw)
            }
            66 => {
                if !input.is_empty() {
                    p.visible = columns(input)?
                }
                let mut out = format!(
                    "Ordre affiché • {}\r\n",
                    p.visible
                        .iter()
                        .map(|n| (n + 1).to_string())
                        .collect::<Vec<_>>()
                        .join(",")
                );
                for (i, h) in LABELS.iter().enumerate() {
                    let _ = write!(out, "\r\n{} • {h}", i + 1);
                }
                out
            }
            67 => {
                let mut out = String::from(
                    "Champs projetés • renseignés / absents / non interprétés / distincts (maximum 5 000)",
                );
                for (h, [n, e, bad, d]) in LABELS.iter().zip(self.quality()) {
                    let _ = write!(out, "\r\n{h} • {n} / {e} / {bad} / {d}");
                }
                out
            }
            68 => {
                let added = match input {
                    "" => 0,
                    "vider" => {
                        p.basket.clear();
                        0
                    }
                    _ => p.add(self, input)?,
                };
                format!(
                    "Panier de ce contexte • {} numéros dont {added} ajoutés. {} présents dans ce relevé.",
                    p.basket.len(),
                    self.matching("", Some(&p.basket))?.len()
                )
            }
            69 => self.table("", Some(&p.basket), &p.visible, a)?,
            70 => {
                p.save_view(key, a, b)?;
                format!(
                    "Vue « {a} » • recherche « {b} » et ordre des colonnes. Aucune ligne conservée."
                )
            }
            71 if input.is_empty() => {
                let mut names: Vec<_> = p
                    .views
                    .iter()
                    .filter(|v| v.schema == key)
                    .map(|v| v.name.as_str())
                    .collect();
                names.sort_by_key(|s| s.to_lowercase());
                format!(
                    "{} vues de cette structure\r\n{}",
                    names.len(),
                    names.join("\r\n")
                )
            }
            71 => {
                let v = &p.views[p.named(&key, a).ok_or(MISSING)?];
                self.table(&v.search, None, &v.visible, b)?
            }
            72 => {
                let i = p.named(&key, a).ok_or(MISSING)?;
                p.views.remove(i);
                format!("Retirer la vue « {a} »")
            }
            73 => {
                let (add, remove, reorder) = changes(&p.reference, &self.columns);
                let mut out = if p.reference.is_empty() {
                    format!("Première structure • {} colonnes", self.columns.len())
                } else {
                    format!(
                        "Colonnes ajoutées • {}\r\nRetirées • {}\r\nOrdre modifié • {}",
                        add.join(", "),
                        remove.join(", "),
                        if reorder { "oui" } else { "non" }
                    )
                };
                if input == "accepter" {
                    p.reference.clone_from(&self.columns);
                    out.push_str("\r\nConserver ces en-têtes comme référence locale.")
                } else if !input.is_empty() {
                    return Err(BAD);
                }
                out
            }
            74 | 75 => {
                if a.is_empty() {
                    return Err(help(op));
                }
                let rows = self.matching(b, (op == 75).then_some(&p.basket))?;
                let list = p
                    .visible
                    .iter()
                    .map(|&i| LABELS[i])
                    .collect::<Vec<_>>()
                    .join(", ");
                export = Some((a.into(), self.export_rows(&rows, &p.visible)?));
                format!("{} tickets en clair dans le CSV • {list}", rows.len())
            }
            _ => return Err(BAD),
        };
        Ok(Plan { output, export })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    fn fixture() -> Run {
        let d: Value = serde_json::from_str(include_str!("../../../parity/index.json")).unwrap();
        let h: Vec<String> = serde_json::from_value(d["inventory"]["Headers"].clone()).unwrap();
        let rows: Vec<Vec<String>> =
            serde_json::from_value(d["inventory"]["Rows"].clone()).unwrap();
        let mut r = Run::default();
        r.titles_only();
        for _ in 0..2 {
            r.page(&h, &rows, Some(4), false).unwrap();
        }
        r
    }
    #[test]
    fn reference_631_grid_and_projection() {
        use base64::{Engine, engine::general_purpose::STANDARD};
        let d: Value = serde_json::from_str(include_str!("../../../parity/records.json")).unwrap();
        let run = fixture();
        assert_eq!(json!(run.quality()), d["quality"]);
        assert_eq!(fingerprint(&run.columns), d["fingerprint"]);
        for v in d["queries"].as_array().unwrap() {
            assert_eq!(
                json!(run.matching(v["q"].as_str().unwrap(), None).unwrap()),
                v["ids"],
                "{v}"
            );
        }
        let mut settings = Settings::new("test");
        settings.validate("test").unwrap();
        assert!(settings.validate("other").is_err());
        let plan = run.records(&mut settings, 74, "tickets.csv").unwrap();
        let (name, bytes) = plan.export.unwrap();
        assert_eq!(name, "tickets.csv");
        assert_eq!(STANDARD.encode(bytes), d["csv"]);
        let rows = run.matching("", None).unwrap();
        assert_eq!(
            STANDARD.encode(run.export_rows(&rows, &ALL).unwrap()),
            d["csv"]
        );
        for v in d["schemas"].as_array().unwrap() {
            let h: Vec<String> = serde_json::from_value(v["h"].clone()).unwrap();
            let (add, remove, order) = changes(&["ID".into(), "Titre".into(), "ID".into()], &h);
            assert_eq!(json!(add), v["Added"]);
            assert_eq!(json!(remove), v["Removed"]);
            assert_eq!(json!(order), v["Reordered"]);
        }
    }
    #[test]
    fn reference_631_basket_views_and_failures() {
        let d: Value = serde_json::from_str(include_str!("../../../parity/records.json")).unwrap();
        let run = fixture();
        let mut p = Settings::new("test");
        assert_eq!(
            p.add(&run, "101,104,104,101").unwrap(),
            d["basket"]["added"]
        );
        assert_eq!(
            json!(run.matching("", Some(&p.basket)).unwrap()),
            d["basket"]["rows"]
        );
        run.records(&mut p, 68, "vider").unwrap();
        assert_eq!(
            json!(run.matching("", Some(&p.basket)).unwrap()),
            d["basket"]["cleared"]
        );
        let key = fingerprint(&run.columns);
        let v = &d["views"];
        for (q, field) in [("écran", "first"), ("vpn", "edited")] {
            run.records(&mut p, 70, &format!("Écrans;{q}")).unwrap();
            assert_eq!(p.views.len(), 1);
            assert_eq!(p.views[0].search, v[field]);
        }
        assert_eq!(
            usize::from(p.named(&"A".repeat(64), "Écrans").is_some()),
            v["wrong"]
        );
        assert!(p.named(&key, "Écrans").is_some());
        run.records(&mut p, 72, "Écrans").unwrap();
        assert_eq!(p.views.len(), v["removed"]);
        assert_eq!(
            json!([
                valid("", "ok"),
                valid(&"x".repeat(120), ""),
                valid(&"x".repeat(121), ""),
                valid("ok", &"y".repeat(2001))
            ]),
            v["valid"]
        );
    }
    #[test]
    fn bad_input_does_not_change_view_or_select_a_different_ticket() {
        let mut r = fixture();
        let mut p = Settings::new("local");
        r.records(&mut p, 66, "1,2").unwrap();
        r.records(&mut p, 70, "Est;alice est").unwrap();
        assert!(
            r.records(&mut p, 71, "Est")
                .unwrap()
                .output
                .contains("101 | Panne")
        );
        let before = p.clone();
        for (op, s) in [
            (66, "2,1,1"),
            (66, "9"),
            (68, "101,9999"),
            (65, "999;3"),
            (65, "101;0"),
            (71, "Autre"),
            (72, "Inconnue"),
        ] {
            assert!(r.records(&mut p, op, s).is_err());
            assert_eq!(before, p);
        }
        assert!(
            r.records(&mut p, 65, "104;3")
                .unwrap()
                .output
                .contains("non interprétée")
        );
        r.columns.swap(0, 1);
        assert!(r.records(&mut p, 71, "Est").is_err());
        r.entries[0].title = " =essai".into();
        let csv = String::from_utf8(r.export_rows(&[0], &p.visible).unwrap()).unwrap();
        assert!(csv.contains("' =essai") && !csv.contains("Alice"));
        assert!(Run::default().records(&mut p, 64, "").is_err());
    }
}
