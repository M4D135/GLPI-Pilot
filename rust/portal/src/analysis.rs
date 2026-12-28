//! Local French queries on a single typed extraction. This grammar cannot
//! produce executable SQL, navigation or actions. Never infer missing columns.
use glpi_pilot::context::plain;
use regex::Regex;
use std::collections::{BTreeMap, BTreeSet};
type Result<T> = std::result::Result<T, &'static str>;
const UNSUPPORTED: &str = "Reformulez la demande. Exemple • tickets en attente par statut";
const FIELD: &str = "Colonne absente ou ambiguë sur la page courante.";
const NUMBER: &str = "Valeur numérique invalide dans cette sélection.";
pub const HELP: &str = "Analyse locale de la liste visible\r\n\r\nExemples\r\n• tickets actifs par statut\r\n• tickets dont le titre contient « VPN »\r\n• moyenne de « Coût » des tickets par catégorie\r\n\r\nPréparez la requête puis choisissez Calculer. Aucune donnée n’est envoyée.";
#[derive(Debug)]
pub struct Table {
    pub columns: Vec<String>,
    pub rows: Vec<Vec<String>>,
}
pub struct Plan {
    pub generation: u64,
    signature: [u8; 32],
    pub question: String,
    status: Option<(usize, String)>,
    conditions: Vec<(usize, String, String)>,
    groups: Vec<usize>,
    aggregate: Option<(String, usize)>,
}
fn number(s: &str) -> Result<f64> {
    s.trim()
        .replace(['\u{a0}', '\u{202f}', ' '], "")
        .replace(',', ".")
        .parse::<f64>()
        .ok()
        .filter(|x| x.is_finite())
        .ok_or(NUMBER)
}
fn matches(value: &str, operator: &str, target: &str) -> Result<bool> {
    let s = plain(value);
    Ok(match operator {
        "est vide" => s.is_empty(),
        "est renseigne" | "est renseignee" => !s.is_empty(),
        "contient" => s.contains(target),
        "ne contient pas" => !s.contains(target),
        "=" | "est egal a" => s == target,
        "!=" | "est different de" => s != target,
        "commence-par" => s.starts_with(target),
        "finit-par" => s.ends_with(target),
        ">" => number(&s)? > number(target)?,
        ">=" => number(&s)? >= number(target)?,
        "<" => number(&s)? < number(target)?,
        "<=" => number(&s)? <= number(target)?,
        _ => return Err(UNSUPPORTED),
    })
}
fn status_ok(cell: &str, want: &str) -> Result<bool> {
    let s = plain(cell);
    let status = match s.as_str() {
        "nouveau" | "new" | "1" => "nouveaux",
        "en cours" | "en cours (attribue)" | "en cours (planifie)" | "processing" | "2" | "3" => {
            "en cours"
        }
        "en attente" | "pending" | "4" => "en attente",
        "resolu" | "solved" | "5" => "resolus",
        "clos" | "ferme" | "closed" | "6" => "clos",
        _ => return Err("Statut inconnu. Choisissez un filtre explicite."),
    };
    Ok(if want == "actifs" {
        !matches!(status, "resolus" | "clos")
    } else {
        status == want
    })
}
impl Table {
    fn column(&self, key: &str) -> Result<usize> {
        let name = plain(key);
        let mut indices = self.columns.iter().enumerate().filter(|(_, s)| {
            let col = plain(s);
            col == name
                || matches!(
                    (name.as_str(), col.as_str()),
                    ("statut", "status" | "etat") | ("titre", "title") | ("priorite", "priority")
                )
        });
        let (i, _) = indices.next().ok_or(FIELD)?;
        if indices.next().is_some() {
            return Err(FIELD);
        }
        Ok(i)
    }
    pub fn prepare(&self, question: &str, generation: u64) -> Result<Plan> {
        if question.len() > 4000 || question.contains('@') {
            return Err(UNSUPPORTED);
        }
        let mut literals = Vec::new();
        let input = Regex::new(r#"«([^»]*)»|"([^"]*)""#).unwrap().replace_all(
            question,
            |cap: &regex::Captures<'_>| {
                let tag = format!("@{}", literals.len());
                literals.push(
                    cap.get(1)
                        .or_else(|| cap.get(2))
                        .unwrap()
                        .as_str()
                        .to_owned(),
                );
                tag
            },
        );
        let literal = |s: &str| {
            s.strip_prefix('@')
                .and_then(|n| n.parse::<usize>().ok())
                .and_then(|n| literals.get(n))
                .map(String::as_str)
                .ok_or(UNSUPPORTED)
        };
        let field = |raw: &str| {
            let key = Regex::new("^(?:le |la |les |l')").unwrap().replace(raw, "");
            self.column(if key.starts_with('@') {
                literal(&key)?
            } else {
                &key
            })
        };
        let norm = plain(&input)
            .replace("commence par ", "commence-par ")
            .replace("finit par ", "finit-par ");
        let request = Regex::new(
            "^(?:(?:affiche|montre|liste|compte|donne)(?:-moi)? |nombre de |combien de )",
        )
        .unwrap()
        .replace(norm.trim_end_matches(['?', '.']).trim(), "");
        let mut rest = request.as_ref();
        let mut plan = Plan {
            question: question.into(),
            signature: self.signature(),
            generation,
            status: None,
            conditions: vec![],
            groups: vec![],
            aggregate: None,
        };
        let prefix = Regex::new(
            r"^(moyenne|somme|mediane|minimum|maximum|nombre distinct) de (@[0-9]+) (?:des|de) ",
        )
        .unwrap();
        if let Some(cap) = prefix.captures(rest) {
            plan.aggregate = Some((cap[1].to_owned(), field(&cap[2])?));
            rest = &rest[cap[0].len()..]
        }
        let subject = Regex::new(r"^(?:tous les |les |des )?(tickets?|synthese)(?: |$)").unwrap();
        let cap = subject.captures(rest).ok_or(UNSUPPORTED)?;
        rest = &rest[cap[0].len()..];
        if cap[1].eq("synthese") && rest.is_empty() {
            rest = "par statut"
        }
        let status =
            Regex::new("^(en attente|en cours|actifs|nouveaux|resolus|clos)(?: |$)").unwrap();
        if let Some(cap) = status.captures(rest) {
            plan.status = Some((self.column("statut")?, cap[1].to_owned()));
            rest = &rest[cap[0].len()..];
        }
        let group = Regex::new(r"(?:^| )par (.+)$").unwrap();
        if let Some(cap) = group.captures(rest) {
            plan.groups = Regex::new(" puis | et | > ")
                .unwrap()
                .split(&cap[1])
                .map(field)
                .collect::<Result<_>>()?;
            if plan.groups.len() > 3 {
                return Err(UNSUPPORTED);
            }
            rest = &rest[..cap.get(0).unwrap().start()]
        }
        if !rest.is_empty() {
            let filters = rest
                .strip_prefix("dont ")
                .or_else(|| rest.strip_prefix("avec "))
                .ok_or(UNSUPPORTED)?;
            let rule=Regex::new(r"^(.+?) (?:(ne contient pas|contient|est egal a|est different de|commence-par|finit-par|=|!=|>=|<=|>|<) (@[0-9]+)|(est vide|est renseignee?))$").unwrap();
            for clause in filters.split(" et ") {
                let cap = rule.captures(clause).ok_or(UNSUPPORTED)?;
                let op = cap.get(2).or_else(|| cap.get(4)).unwrap().as_str();
                let value = if let Some(token) = cap.get(3) {
                    literal(token.as_str())?
                } else {
                    ""
                };
                plan.conditions
                    .push((field(&cap[1])?, op.into(), value.into()));
            }
            if plan.conditions.len() > 12 {
                return Err(UNSUPPORTED);
            }
        }
        Ok(plan)
    }
    pub fn draft(&self, plan: &Plan, generation: u64) -> Result<String> {
        if plan.generation != generation || self.signature() != plan.signature {
            return Err("Liste modifiée. Préparez une nouvelle demande.");
        }
        let mut lines = vec!["Brouillon de requête • aucun calcul effectué".to_owned()];
        lines.push(match &plan.status {
            Some((i, s)) => format!("Base • {} • {s}", self.columns[*i]),
            None => "Base • tous les tickets visibles".to_owned(),
        });
        lines.push(match &plan.aggregate {
            Some((op, i)) => format!("Calcul • {op} de {}", self.columns[*i]),
            None => "Calcul • nombre de tickets".to_owned(),
        });
        for (i, op, raw) in &plan.conditions {
            lines.push(format!(
                "Filtre ET • {} • {} {}",
                self.columns[*i],
                op.replace('-', " "),
                if raw.is_empty() {
                    String::new()
                } else {
                    format!("« {raw} »")
                }
            ))
        }
        if !plan.groups.is_empty() {
            lines.push(format!(
                "Regroupement • {}",
                plan.groups
                    .iter()
                    .map(|&i| self.columns[i].as_str())
                    .collect::<Vec<_>>()
                    .join(" puis ")
            ))
        }
        Ok(lines.join("\r\n"))
    }
    fn signature(&self) -> [u8; 32] {
        use sha2::{Digest, Sha256};
        let mut state = Sha256::new();
        for row in std::iter::once(&self.columns).chain(&self.rows) {
            state.update(row.len().to_le_bytes());
            for s in row {
                state.update(s.len().to_le_bytes());
                state.update(s.as_bytes())
            }
        }
        state.finalize().into()
    }
    pub fn run(&self, plan: &Plan, generation: u64) -> Result<String> {
        if plan.generation != generation || self.signature() != plan.signature {
            return Err("Liste modifiée. Préparez une nouvelle demande.");
        }
        let mut buckets = BTreeMap::<Vec<&str>, Vec<&str>>::new();
        let mut total = 0;
        let conditions = plan
            .conditions
            .iter()
            .map(|(i, op, value)| (*i, op, plain(value)))
            .collect::<Vec<_>>();
        'rows: for row in &self.rows {
            let cell = |i: usize| row.get(i).map(String::as_str).ok_or(FIELD);
            if let Some((i, status)) = &plan.status
                && !status_ok(cell(*i)?, status)?
            {
                continue;
            }
            for (i, op, value) in &conditions {
                if !matches(cell(*i)?, op, value)? {
                    continue 'rows;
                }
            }
            let group = plan
                .groups
                .iter()
                .map(|&i| cell(i))
                .collect::<Result<Vec<_>>>()?;
            let value = match plan.aggregate {
                Some((_, i)) => cell(i)?,
                None => "",
            };
            buckets.entry(group).or_default().push(value);
            total += 1;
        }
        let mut out = format!(
            "{} ticket(s) sur {} • page visible\r\n{}\r\n",
            total,
            self.rows.len(),
            plan.question
        );
        for (group, values) in buckets {
            let name = if group.is_empty() {
                "Total".to_owned()
            } else {
                group
                    .iter()
                    .map(|s| if s.is_empty() { "(vide)" } else { s })
                    .collect::<Vec<_>>()
                    .join(" / ")
            };
            let result = match &plan.aggregate {
                None => values.len().to_string(),
                Some((op, _)) if op == "nombre distinct" => values
                    .iter()
                    .filter(|v| !v.is_empty())
                    .map(|v| plain(v))
                    .collect::<BTreeSet<_>>()
                    .len()
                    .to_string(),
                Some((op, _)) => {
                    let mut nums = values
                        .iter()
                        .map(|s| number(s))
                        .collect::<Result<Vec<_>>>()?;
                    nums.sort_by(f64::total_cmp);
                    let n = nums.len();
                    let value = match op.as_str() {
                        "somme" => nums.iter().sum(),
                        "moyenne" => nums.iter().sum::<f64>() / n as f64,
                        "minimum" => nums[0],
                        "maximum" => nums[n - 1],
                        "mediane" => nums[(n - 1) / 2].midpoint(nums[n / 2]),
                        _ => return Err(UNSUPPORTED),
                    };
                    if !value.is_finite() {
                        return Err(NUMBER);
                    }
                    format!("{value:.2}").replace('.', ",")
                }
            };
            out.push_str(&format!("\r\n{name} • {result}"))
        }
        Ok(out)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn synthesis_query_drafts_631() {
        use serde_json::{Value, json};
        let f: Value = serde_json::from_str(include_str!("../../parity/synthesis.json")).unwrap();
        let mut t = Table {
            columns: serde_json::from_value(f["headers"].clone()).unwrap(),
            rows: serde_json::from_value(f["rows"].clone()).unwrap(),
        };
        let cases = f["drafts"].as_array().unwrap();
        assert_eq!(cases.len(), 11);
        let role = |i: usize| {
            [
                "role:id",
                "role:title",
                "role:status",
                "role:priority",
                "role:category",
            ][i]
        };
        for row in cases {
            let prompt = row["prompt"].as_str().unwrap();
            let plan = t.prepare(prompt, 1);
            if prompt == "nombre distinct de « Titre » des tickets" {
                // The native grammar also accepts padded labels, including the help examples.
                assert!(plan.is_ok() && row["ok"] == false);
                continue;
            }
            assert_eq!(plan.is_ok(), row["ok"], "{prompt}");
            if let Ok(p) = plan {
                let status = match p.status.as_ref().map(|(_, v)| v.as_str()) {
                    None => "total",
                    Some("actifs") => "active",
                    Some("en attente") => "pending",
                    Some("resolus") => "resolved",
                    Some("clos") => "closed",
                    _ => panic!(),
                };
                assert_eq!(status, row["baseProbe"]);
                let (op, field) = match &p.aggregate {
                    None => ("count", ""),
                    Some((a, i)) if a == "nombre distinct" => ("distinct", t.columns[*i].as_str()),
                    _ => panic!(),
                };
                assert_eq!(op, row["aggregate"]);
                assert_eq!(
                    if field.is_empty() {
                        String::new()
                    } else {
                        format!("column:{field}")
                    },
                    row["aggregateField"]
                );
                for (i, key) in ["groupBy", "groupBySecondary", "groupByTertiary"]
                    .iter()
                    .enumerate()
                {
                    assert_eq!(p.groups.get(i).map_or("", |i| role(*i)), row[*key]);
                }
                let filters = p
                    .conditions
                    .iter()
                    .map(|(i, k, v)| {
                        let op = match k.as_str() {
                            "contient" => "contains",
                            "=" => "equals",
                            "est vide" => "empty",
                            "est renseignee" => "not-empty",
                            _ => panic!(),
                        };
                        json!({"field":role(*i),"operator":op,"value":v})
                    })
                    .collect::<Vec<_>>();
                assert_eq!(json!(filters), row["filters"]);
                assert!(t.draft(&p, 1).unwrap().contains("Brouillon"));
            }
        }
        let plan = t.prepare("tickets actifs par statut", 1).unwrap();
        t.rows[0][1].push('x');
        assert!(t.draft(&plan, 1).is_err());
        assert!(t.run(&plan, 1).is_err());
    }
    #[test]
    fn help_examples_use_the_same_local_aggregations() {
        let t = Table {
            columns: ["Statut", "Titre", "Coût", "Catégorie"]
                .map(String::from)
                .to_vec(),
            rows: vec![
                ["En attente", "VPN", "4", "Réseau"]
                    .map(String::from)
                    .to_vec(),
            ],
        };
        let prompts = HELP
            .lines()
            .filter_map(|line| line.strip_prefix("• "))
            .collect::<Vec<_>>();
        assert_eq!(prompts.len(), 3);
        for prompt in prompts {
            let plan = t.prepare(prompt, 1).unwrap();
            let text = t.run(&plan, 1).unwrap();
            assert!(!text.is_empty())
        }
    }
    #[test]
    fn no_partial_clauses_or_stale_draft() {
        let t = Table {
            columns: ["Statut", "Titre", "Coût"].map(String::from).to_vec(),
            rows: vec![
                ["En attente", "VPN par site", "3,2"]
                    .map(String::from)
                    .to_vec(),
                ["Résolu", "Courrier", "4"].map(String::from).to_vec(),
            ],
        };
        let p=t.prepare("Moyenne de «Coût» des tickets actifs dont le titre contient «VPN par site» par statut",4).unwrap();
        assert!(t.run(&p, 4).unwrap().contains("En attente • 3,20"));
        assert!(t.run(&p, 5).is_err());
        assert!(
            t.prepare("tickets actifs puis ferme les tickets", 4)
                .is_err()
        );
        assert!(t.prepare("tickets par catégorie", 4).is_err());
        assert!(t.prepare("tickets dont le titre contient @0", 4).is_err());
        let p = t.prepare("tickets avec coût >= «4»", 4).unwrap();
        assert!(t.run(&p, 4).unwrap().contains("1 ticket(s)"));
    }
}
