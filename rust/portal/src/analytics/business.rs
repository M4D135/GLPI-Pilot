//! Selection-scoped volume thresholds, evaluated only on a verified collection.
use super::*;
use crate::{
    boards::Board,
    conversations::date,
    harvest::Run,
    signals::{METRICS, Sample},
    team,
};
use glpi_pilot::context::plain;
use std::fmt::Write;
const INPUT: &str = "Indiquez titre, lieu, technicien, groupe, début et fin, séparés par des points-virgules. Champs facultatifs.";
const RULE: &str = "Indicateur;unité;avertissement;critique;sens. Unité • count, selection-total, selection-active, source-total ou source-active. Sens • haut ou bas.";
const COLUMNS: &str = "Indicateurs séparés par des virgules • total, active, new, processing, pending, resolved, closed, unknown-status.";
const NONE: &str = "La base est vide, inconnue ou ne contient pas tous les tickets mesurés.";
pub fn help(op: usize) -> &'static str {
    match op {
        76 => "Vue métier de la sélection enregistrée, avec ses seuils. Aucune saisie.",
        77 => "Sélection enregistrée et règles de la vue métier locale.",
        78 => {
            "Révision;texte du titre;lieu;technicien;groupe;début;fin. Dates d’ouverture incluses. Une révision seule rétablit tous les tickets."
        }
        79 => COLUMNS,
        80 => {
            "Révision;nom de vue;indicateurs séparés par des virgules. Exemple • 0;Support;active,new,closed"
        }
        81 => {
            "Révision • rétablir les indicateurs, la sélection et les seuils de la vue métier locale."
        }
        82 => {
            "Révision • copier les indicateurs de cette vue dans un nouveau tableau personnel indépendant, hors filtres et règles."
        }
        83 => {
            "Révision;indicateur;unité;avertissement;critique;sens défavorable (haut ou bas). Exemple • 1;active;selection-total;25;50;haut. Les égalités ne franchissent pas les seuils."
        }
        84 => "Révision;indicateur • enlever le seuil de cette sélection exacte.",
        85 => {
            "Indicateur • préparer les numéros de tickets séparés par des points-virgules, puis confirmer la copie dans le presse-papiers."
        }
        86 => INPUT,
        _ => RULE,
    }
}
mod day_format {
    use super::*;
    pub fn serialize<S: serde::Serializer>(
        value: &Option<NaiveDate>,
        serializer: S,
    ) -> std::result::Result<S::Ok, S::Error> {
        value.map(|d| d.to_string()).serialize(serializer)
    }
    pub fn deserialize<'de, D: serde::Deserializer<'de>>(
        decoder: D,
    ) -> std::result::Result<Option<NaiveDate>, D::Error> {
        Option::<String>::deserialize(decoder)?
            .map(|s| s.parse().map_err(serde::de::Error::custom))
            .transpose()
    }
}
#[derive(Clone, Debug, Serialize, Deserialize, Default, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
struct Selection {
    title: String,
    place: String,
    tech: String,
    group: String,
    #[serde(with = "day_format")]
    from: Option<NaiveDate>,
    #[serde(with = "day_format")]
    to: Option<NaiveDate>,
}
impl Selection {
    fn parse(f: &[&str]) -> Result<Self> {
        if f.len() > 6 {
            return Err(INPUT);
        }
        let get = |i| f.get(i).copied().unwrap_or("");
        let day = |i| {
            if get(i).is_empty() {
                Ok(None)
            } else {
                date(get(i)).map(Some).ok_or(INPUT)
            }
        };
        let s = Self {
            title: get(0).into(),
            place: get(1).into(),
            tech: get(2).into(),
            group: get(3).into(),
            from: day(4)?,
            to: day(5)?,
        };
        s.check()?;
        Ok(s)
    }
    fn check(&self) -> Result<()> {
        if [&self.title, &self.place, &self.tech, &self.group]
            .iter()
            .any(|s| !s.is_empty() && !safe(s, 120))
            || matches!((self.from,self.to),(Some(a),Some(b)) if a>b)
        {
            return Err(INPUT);
        }
        Ok(())
    }
    fn label(&self) -> String {
        let d = |t: Option<NaiveDate>| t.map(|x| x.to_string()).unwrap_or_default();
        let mut v = vec![];
        for (k, s) in [
            ("titre", &self.title),
            ("lieu", &self.place),
            ("technicien", &self.tech),
            ("groupe", &self.group),
            ("du", &d(self.from)),
            ("au", &d(self.to)),
        ] {
            if !s.is_empty() {
                v.push(format!("{k} • {s}"))
            }
        }
        if v.is_empty() {
            "Tous les tickets".into()
        } else {
            v.join(", ")
        }
    }
    fn rows(&self, run: &Run, sample: &Sample) -> Result<HashSet<usize>> {
        run.require_owners(!self.tech.is_empty(), !self.group.is_empty())?;
        let places = if self.place.is_empty() {
            None
        } else {
            Some(run.locations()?)
        };
        let keyword = plain(&self.title);
        let same = |filter: &str, s: &str| {
            filter.is_empty()
                || s.trim().eq_ignore_ascii_case(filter)
                || s.trim().to_lowercase() == filter.to_lowercase()
        };
        let mut rows = HashSet::new();
        for &i in sample.cohort("total")? {
            let e = run.entries().get(i).ok_or(STALE)?;
            let owner = run.owners().get(i).ok_or(STALE)?;
            if !same(&self.tech, &owner[0])
                || !same(&self.group, &owner[1])
                || places.is_some_and(|p| p.get(i).is_none_or(|s| !same(&self.place, s)))
                || !self.title.is_empty() && !plain(&e.title).contains(&keyword)
            {
                continue;
            }
            if self.from.is_some() || self.to.is_some() {
                let d=date(&e.opened).ok_or("Date d’ouverture inconnue sur une ligne candidate. Vérifiez la colonne de date.")?;
                if self.from.is_some_and(|x| d < x) || self.to.is_some_and(|x| d > x) {
                    continue;
                }
            }
            rows.insert(i);
        }
        Ok(rows)
    }
}
fn safe(s: &str, n: usize) -> bool {
    text(s, n)
        && s.trim() == s
        && !s.contains(';')
        && !s
            .chars()
            .any(|c| matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
}
fn name(key: &str) -> Result<&'static str> {
    METRICS[..8]
        .iter()
        .find(|m| m.0 == key)
        .map(|m| m.1)
        .ok_or(COLUMNS)
}
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Rule {
    filter: Selection,
    key: String,
    unit: String,
    warning: f64,
    critical: f64,
    high: bool,
}
fn valid(w: f64, c: f64, high: bool, max: f64) -> bool {
    (0.0..=max).contains(&w) && (0.0..=max).contains(&c) && if high { c >= w } else { c <= w }
}
pub(crate) fn weather(
    value: Option<f64>,
    warning: Option<f64>,
    critical: Option<f64>,
    high: bool,
    complete: bool,
) -> (&'static str, &'static str) {
    let Some(n) = value.filter(|v| v.is_finite()) else {
        return ("unknown", "Donnée indisponible");
    };
    let Some((w, c)) = warning
        .zip(critical)
        .filter(|&(w, c)| valid(w, c, high, 1e12))
    else {
        return ("unknown", "Seuils à définir");
    };
    if !complete {
        return ("partial", "Relevé à vérifier");
    }
    let beyond = |v| if high { n > v } else { n < v };
    if beyond(c) {
        ("rain", "Sous tension")
    } else if beyond(w) {
        ("watch", "À surveiller")
    } else {
        ("sun", "Maîtrisé")
    }
}
impl Rule {
    fn check(&self) -> Result<()> {
        name(&self.key)?;
        self.filter.check()?;
        let max = match self.unit.as_str() {
            "count" => 1e12,
            "selection-total" | "selection-active" | "source-total" | "source-active" => 100.0,
            _ => return Err(RULE),
        };
        if !valid(self.warning, self.critical, self.high, max) {
            return Err("Seuils invalides pour ce sens et cette unité.");
        }
        Ok(())
    }
    fn evaluate(&self, s: &Sample, selection: &HashSet<usize>, rows: &[usize]) -> String {
        let n = rows.len() as f64;
        let mut denominator = String::new();
        let mut complete =
            self.key == "total" || s.cohort("unknown-status").is_ok_and(|v| v.is_empty());
        let value = if self.unit == "count" {
            Some(n)
        } else {
            let (scope, base) = self.unit.split_once('-').unwrap_or_default();
            if base == "active" {
                complete &= s.cohort("unknown-status").is_ok_and(|v| v.is_empty())
            }
            let population = s
                .cohort(base)
                .unwrap_or_default()
                .iter()
                .copied()
                .filter(|i| scope == "source" || selection.contains(i))
                .collect::<HashSet<_>>();
            if population.is_empty() || !rows.iter().all(|i| population.contains(i)) {
                None
            } else {
                let percentage = 100.0 * n / population.len() as f64;
                denominator = format!(
                    " • {} / {} • {:.2} % • {}",
                    rows.len(),
                    population.len(),
                    percentage,
                    self.unit
                );
                Some(percentage)
            }
        };
        let (_, status) = weather(
            value,
            Some(self.warning),
            Some(self.critical),
            self.high,
            complete,
        );
        let relation = if self.high { ">" } else { "<" };
        format!(
            "{denominator} • {status} • {relation} {} / {relation} {}{}",
            self.warning,
            self.critical,
            if value.is_none() {
                format!(" • {NONE}")
            } else {
                String::new()
            }
        )
    }
}
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Business {
    title: String,
    metrics: Vec<String>,
    filter: Selection,
    rules: Vec<Rule>,
}
impl Default for Business {
    fn default() -> Self {
        Self {
            title: "Pilotage du support".into(),
            metrics: ["total", "active", "new", "pending", "resolved", "closed"]
                .map(str::to_string)
                .to_vec(),
            filter: Selection::default(),
            rules: vec![],
        }
    }
}
impl Business {
    pub fn check(&self) -> Result<()> {
        if !safe(&self.title, 100)
            || self.metrics.is_empty()
            || self.metrics.len() > 8
            || self.rules.len() > 100
        {
            return Err(COLUMNS);
        }
        self.filter.check()?;
        let mut keys = HashSet::new();
        for m in &self.metrics {
            name(m)?;
            if !keys.insert(m) {
                return Err("Indicateur en double.");
            }
        }
        for (i, r) in self.rules.iter().enumerate() {
            r.check()?;
            if self.rules[..i]
                .iter()
                .any(|a| a.filter == r.filter && a.key == r.key)
            {
                return Err(INVALID);
            }
        }
        Ok(())
    }
    fn matching(&self, key: &str) -> bool {
        self.metrics.iter().any(|m| m == key)
    }
    fn render(&self, run: &Run, s: &Sample) -> Result<String> {
        let selected = self.filter.rows(run, s)?;
        let mut report = format!(
            "{} • {} / {} tickets\r\n{}",
            self.title,
            selected.len(),
            run.entries().len(),
            self.filter.label()
        );
        for key in &self.metrics {
            let _ = write!(report, "\r\n{} ({key}) • ", name(key)?);
            let Ok(group) = s.cohort(key) else {
                report.push_str("Donnée indisponible");
                continue;
            };
            let rows = group
                .iter()
                .copied()
                .filter(|n| selected.contains(n))
                .collect::<Vec<_>>();
            let _ = write!(report, "{}", rows.len());
            if let Some(r) = self
                .rules
                .iter()
                .find(|r| r.filter == self.filter && r.key == *key)
            {
                report.push_str(&r.evaluate(s, &selected, &rows))
            }
        }
        Ok(report)
    }
}
impl Book {
    pub fn business_view(
        &mut self,
        run: &Run,
        s: &Sample,
        op: usize,
        input: &str,
    ) -> Result<String> {
        let mut f = input.split(';').map(str::trim).collect::<Vec<_>>();
        let mut view = self.business.clone();
        let mut note = String::new();
        if matches!(op, 78 | 80..=84) {
            if f[0].parse() != Ok(self.revision) {
                return Err(STALE);
            }
            f.remove(0);
        }
        match (op, &f[..]) {
            (76, [""]) => (),
            (77 | 79, [""]) => {
                let mut out = format!(
                    "{} • {}\r\n{}\r\n{} règle(s) au total, dont pour la sélection courante",
                    view.title,
                    view.metrics.join(","),
                    view.filter.label(),
                    view.rules.len()
                );
                for r in view.rules.iter().filter(|r| r.filter == view.filter) {
                    let _ = write!(
                        out,
                        "\r\n{} • {} • {} / {} • {}",
                        r.key,
                        r.unit,
                        r.warning,
                        r.critical,
                        if r.high { "haut" } else { "bas" }
                    );
                }
                return Ok(format!("{out}\r\n{COLUMNS}"));
            }
            (78 | 86, fields) => {
                view.filter = Selection::parse(fields)?;
                if op == 86 {
                    return Ok(format!(
                        "Aperçu sans enregistrement\r\n{}",
                        view.render(run, s)?
                    ));
                }
            }
            (80, [title, metrics]) => {
                view.title = title.to_string();
                view.metrics = metrics.split(',').map(|s| s.trim().to_owned()).collect();
                note = "Réglages de la vue. Les règles masquées sont conservées.\r\n".into();
            }
            (81, []) => {
                note = format!(
                    "Réinitialiser la vue métier locale et retirer ses {} règle(s).\r\n",
                    view.rules.len()
                );
                view = Business::default()
            }
            (82, []) => {
                let mut b = Board::new(team::guid()?, &format!("{} · copie", view.title));
                for k in &view.metrics {
                    b.add(team::guid()?, k, name(k)?)
                }
                let mut next = self.journal.current.clone();
                next.active_board_id = b.id.clone();
                next.boards.push(b);
                self.journal.save(next)?;
                return Ok(format!(
                    "Copier les {} indicateurs de « {} » vers les tableaux personnels. La copie utilise tout le relevé, sans les règles ni les filtres.",
                    view.metrics.len(),
                    view.title
                ));
            }
            (83, [key, unit, w, c, sense]) => {
                if !view.matching(key) {
                    return Err(COLUMNS);
                }
                let r = Rule {
                    filter: view.filter.clone(),
                    key: key.to_string(),
                    unit: unit.to_string(),
                    warning: w.replace(',', ".").parse().map_err(|_| RULE)?,
                    critical: c.replace(',', ".").parse().map_err(|_| RULE)?,
                    high: match *sense {
                        "haut" => true,
                        "bas" => false,
                        _ => return Err(RULE),
                    },
                };
                r.check()?;
                view.rules
                    .retain(|a| a.filter != r.filter || a.key != r.key);
                note = format!("Définir les seuils de {key} en {unit} • {sense} • {w} / {c}.\r\n");
                view.rules.push(r);
            }
            (84, [key]) => {
                let n = view.rules.len();
                view.rules
                    .retain(|a| a.filter != view.filter || a.key != *key);
                if n == view.rules.len() {
                    return Err("Aucune règle pour cette sélection.");
                }
                note = format!("Retirer les seuils de {key} pour cette sélection.\r\n");
            }
            (85, [key]) if view.matching(key) => {
                let selected = view.filter.rows(run, s)?;
                let ids = s
                    .cohort(key)?
                    .iter()
                    .filter(|n| selected.contains(n))
                    .map(|&i| run.entries().get(i).map(|t| t.id.to_string()).ok_or(STALE))
                    .collect::<Result<Vec<_>>>()?
                    .join(";");
                if ids.is_empty() || ids.len() > 2_000_000 {
                    return Err("Sélection vide ou trop longue.");
                }
                return Ok(ids);
            }
            _ => return Err(help(op)),
        }
        view.check()?;
        let output = view.render(run, s)?;
        self.business = view;
        Ok(format!("{note}{output}"))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn exact_date_owner_and_group_filters_and_unknown_dates() {
        let mut r = Run::default();
        r.titles_only();
        let columns = [
            "ID",
            "Titre",
            "Statut",
            "Date de création",
            "Technicien",
            "Groupe de techniciens",
        ]
        .map(String::from);
        let rows = [
            [
                "42",
                "Écran",
                "Nouveau",
                "2026-03-01 10:00",
                "Alice",
                "Support",
            ],
            ["44", "Clavier", "Clos", "2026-03-30", "Bob", "Support"],
            ["91", "Écran", "Nouveau", "", "Carl", "Autre"],
        ]
        .map(|a| a.map(String::from).to_vec());
        for _ in 0..2 {
            r.page(&columns, &rows, Some(3), false).unwrap()
        }
        let s = r.sample(1, true).unwrap();
        let mut b = Book::new("source");
        let preview = |b: &mut Book, input: &str| b.business_view(&r, &s, 86, input);
        assert!(
            preview(&mut b, "ecran;;Alice;Support;01/03/2026;2026-03-01")
                .unwrap()
                .contains("1 / 3")
        );
        assert!(preview(&mut b, ";;;;2026-03-01;2026-03-31").is_err());
        assert!(preview(&mut b, ";;;;2026-04-01;2026-03-01").is_err());
        assert!(preview(&mut b, ";Paris").is_err());
        b.business_view(&r, &s, 78, "0;;;Alice;Support;2026-03-01;2026-03-31")
            .unwrap();
        let bytes = serde_json::to_vec(&b).unwrap();
        assert_eq!(b, serde_json::from_slice::<Book>(&bytes).unwrap());
        assert!(!String::from_utf8(bytes).unwrap().contains("Écran"));
    }
    #[test]
    fn pinned_volume_weather_respects_strict_boundaries() {
        let samples: Vec<serde_json::Value> =
            serde_json::from_str(include_str!("../../../parity/weather.json")).unwrap();
        assert_eq!(samples.len(), 26);
        for case in samples {
            let (state, title) = weather(
                case["value"].as_f64(),
                case["warning"].as_f64(),
                case["critical"].as_f64(),
                case["lower"].as_bool().unwrap(),
                case["complete"].as_bool().unwrap(),
            );
            assert_eq!(state, case["state"]);
            assert_eq!(title, case["title"]);
        }
    }
    #[test]
    fn selection_is_scoped_and_denominator_must_contain_numerator() {
        let mut r = Run::default();
        r.titles_only();
        let columns = ["ID", "Titre", "Statut", "Lieu"].map(String::from);
        let rows = [
            ["42", "Écran", "Nouveau", "Paris"],
            ["44", "Clavier", "Clos", "Paris"],
            ["91", "Écran", "Nouveau", "Tours"],
        ]
        .map(|a| a.map(String::from).to_vec());
        for _ in 0..2 {
            r.page(&columns, &rows, Some(3), false).unwrap()
        }
        let s = r.sample(1, true).unwrap();
        let edit = |b: &mut Book, op, input: &str| b.business_view(&r, &s, op, input);
        let mut b = Book::new("source");
        let before = b.clone();
        assert!(edit(&mut b, 86, "ecran;Paris").unwrap().contains("1 / 3"));
        assert_eq!(b, before);
        assert!(edit(&mut b, 78, "0;;Paris").unwrap().contains("2 / 3"));
        assert_eq!(edit(&mut b, 85, "total").unwrap(), "42;44");
        assert!(
            edit(&mut b, 83, "0;active;selection-total;25;50;haut")
                .unwrap()
                .contains("À surveiller")
        );
        assert!(
            edit(&mut b, 83, "0;closed;selection-active;25;50;haut")
                .unwrap()
                .contains(NONE)
        );
        let saved = b.clone();
        assert!(edit(&mut b, 83, "0;active;count;2;1;haut").is_err());
        assert!(edit(&mut b, 80, "0;Nom;total,total").is_err());
        assert!(edit(&mut b, 81, "1").is_err());
        assert_eq!(b, saved);
        assert!(!edit(&mut b, 78, "0;;Tours").unwrap().contains("surveiller"));
        assert!(edit(&mut b, 84, "0;active").is_err());
        edit(&mut b, 78, "0;;Paris").unwrap();
        edit(&mut b, 84, "0;active").unwrap();
        edit(&mut b, 80, "0;Service;active,closed").unwrap();
        edit(&mut b, 82, "0").unwrap();
        assert_eq!(b.journal.current.active().unwrap().widgets.len(), 2);
        b.validate("source").unwrap();
        b.journal.step(false).unwrap();
        edit(&mut b, 81, "0").unwrap();
        assert_eq!(b.business, Business::default());
        let mut raw = serde_json::to_value(&b).unwrap();
        raw.as_object_mut().unwrap().remove("business");
        assert_eq!(serde_json::from_value::<Book>(raw).unwrap(), b);
        assert!(b.validate("other").is_err());
    }
}
