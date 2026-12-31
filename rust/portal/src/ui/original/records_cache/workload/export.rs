//! Export the complete list in name order. It is independent of the page,
//! the search string, favorites and the targets used to sort the cards.
use super::*;
use crate::history::csv_row;

#[derive(Debug, PartialEq)]
pub(in crate::ui::original) struct File {
    pub name: String,
    pub rows: usize,
    pub bytes: Vec<u8>,
}
impl File {
    pub(in crate::ui::original) fn result(&self, name: &str) -> Value {
        json!({"saved":true,"name":name,"rows":self.rows})
    }
}
const HEADERS: [&str; 9] = [
    "Technicien",
    "Tickets observés",
    "Actifs",
    "Priorité élevée",
    "Échéance dépassée",
    "Statuts inconnus",
    "Objectif local",
    "Capacité déclarée (min)",
    "Couverture",
];
pub(super) fn day(a: &Value, today: NaiveDate) -> Local<NaiveDate> {
    match field(a, "date", 40, "Champ texte invalide : date")? {
        "" => Ok(today),
        v => NaiveDate::parse_from_str(v, "%Y-%m-%d")
            .ok()
            .filter(|d| d.to_string() == v)
            .ok_or(DATE),
    }
}
impl Context<'_> {
    pub(in crate::ui::original) fn choose(&self, role: Role, a: &Value) -> Local<String> {
        demo::tableaux::check_access(role, "workplace.technicians.me")?;
        let name = key(field(a, "technicianKey", 400, KEY)?);
        if name.is_empty() || name.chars().any(char::is_control) {
            return Err(IDENTITY);
        }
        if !Activity::read(self.data.ok_or(NONE)?)
            .people
            .contains_key(&name)
        {
            return Err("Choisissez une identité présente dans ce relevé.");
        }
        Ok(name)
    }
    pub(in crate::ui::original) fn csv(&self, role: Role, a: &Value, book: &Book) -> Local<File> {
        demo::tableaux::check_access(role, "workplace.technicians.export")?;
        if a["revision"] != self.revision {
            return Err(REV);
        }
        let source = self.data.ok_or(NONE)?;
        let at = day(a, self.today)?;
        let coverage = if source.complete {
            "Relevé complet"
        } else {
            "Relevé partiel ou non confirmé"
        };
        let activity = Activity::read(source);
        let mut ordered: Vec<_> = activity.people.values().collect();
        ordered.sort_by(|a, b| demo::vues::by_text(&a.name, &b.name));
        let mut csv = String::from("\u{feff}");
        csv_row(&mut csv, &HEADERS)?;
        for p in &ordered {
            let pref = book.workload_preference(&p.identity)?;
            let count = |m| {
                p.count(source, m)
                    .map(|n| n.to_string())
                    .unwrap_or_default()
            };
            let objective = pref["activeTarget"]
                .as_u64()
                .map(|n| n.to_string())
                .unwrap_or_default();
            let capacity = prefs::capacities(&pref, at)?[2]
                .map(|n| n.to_string())
                .unwrap_or_default();
            csv_row(
                &mut csv,
                &[
                    &p.name,
                    &count(0),
                    &count(1),
                    &count(3),
                    &count(4),
                    &(p.rows[0].len() - p.samples[1]).to_string(),
                    &objective,
                    &capacity,
                    coverage,
                ],
            )?;
        }
        Ok(File {
            name: format!("GLPI-Equipe-{}.csv", at.format("%Y%m%d")),
            rows: ordered.len(),
            bytes: csv.into_bytes(),
        })
    }
}
